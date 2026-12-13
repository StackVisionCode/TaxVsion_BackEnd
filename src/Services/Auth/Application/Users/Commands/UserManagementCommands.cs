using System.Text.Json;
using BuildingBlocks.Common;
using BuildingBlocks.Messaging.AuthIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Application.ApplicationAccess.PortalAccounts;
using TaxVision.Auth.Application.Common;
using TaxVision.Auth.Application.Credentials.Commands;
using TaxVision.Auth.Application.Mfa;
using TaxVision.Auth.Application.Offboarding;
using TaxVision.Auth.Application.Sessions;
using TaxVision.Auth.Application.Users.Avatars;
using TaxVision.Auth.Domain.Audit;
using TaxVision.Auth.Domain.Credentials;
using TaxVision.Auth.Domain.Offboarding;
using TaxVision.Auth.Domain.Roles;
using TaxVision.Auth.Domain.Users;
using Wolverine;

namespace TaxVision.Auth.Application.Users.Commands;

// ---------------------------------------------------------------------------
// Desactivar usuario (libera asiento, corta sesiones)
// ---------------------------------------------------------------------------

/// <summary>Desactiva un usuario (baja reversible): corta sus sesiones y deja de contar para el cupo del
/// plan. NO libera un asiento COMPRADO — eso lo hace Subscription al consumir el evento.</summary>
/// <param name="CallerActorType">
/// Actor type real del caller, leído del JWT y nunca del cuerpo. Solo se usa para la jerarquía: un
/// empleado con <c>users.manage</c> no da de baja a un administrador. <c>null</c> = desconocido, y
/// entonces la jerarquía se aplica igual (fail-closed).
/// </param>
public sealed record DeactivateUserCommand(
    Guid TenantId,
    Guid TargetUserId,
    Guid RequestedByUserId,
    UserActorType? CallerActorType = null
);

/// <summary>Desactiva al usuario objetivo, revoca sesiones y tokens, y publica el evento de integración correspondiente.</summary>
public static class DeactivateUserHandler
{
    public static async Task<Result> Handle(
        DeactivateUserCommand command,
        IUserRepository users,
        ITenantAdminLock adminLock,
        SessionAccessCutoff accessCutoff,
        IAuthAuditWriter audit,
        IRequestContext request,
        ICorrelationContext correlation,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        ICredentialTokenRepository credentials,
        PortalAccountLimitGuard portalAccounts,
        IPlatformOwners owners,
        CancellationToken ct
    )
    {
        var target = await users.GetByIdAsync(command.TargetUserId, ct);
        if (target is null || target.TenantId != command.TenantId)
            return Result.Failure(new Error("User.NotFound", "User does not exist in this tenant."));

        var byOther = target.EnsureCanBeDeactivatedBy(command.RequestedByUserId);
        if (byOther.IsFailure)
            return byOther;

        if (!target.IsActive)
            return Result.Success();

        // Jerarquía: users.manage alcanza para dar de baja a un empleado, no a un administrador.
        // Un empleado con el permiso delegado podía desactivar a su propio jefe.
        var callerIsAdmin = command.CallerActorType is UserActorType.TenantAdmin or UserActorType.PlatformAdmin;
        if (target.ActorType is UserActorType.TenantAdmin or UserActorType.PlatformAdmin && !callerIsAdmin)
        {
            return Result.Failure(
                new Error("User.Hierarchy", "Only an administrator can deactivate another administrator.")
            );
        }

        // Y nunca se queda el tenant sin ningún administrador activo — el mismo guard que ya tenía
        // el retiro definitivo (Offboard), que la baja reversible no tenía. Se cuenta bajo el candado
        // del tenant: dos bajas en paralelo no pueden contar las dos el mismo número.
        if (target.ActorType == UserActorType.TenantAdmin)
        {
            await adminLock.AcquireAsync(command.TenantId, ct);
            if (await users.CountActiveAdminsAsync(command.TenantId, ct) <= 1)
                return Result.Failure(
                    new Error("User.LastAdmin", "You cannot deactivate the last active administrator.")
                );
        }

        // Oficina de plataforma: solo un Owner da de baja a otro Owner y nunca al último.
        var ownerGuard = await PlatformOwnerGuard.EnsureCanRemoveAsync(
            command.TenantId,
            command.RequestedByUserId,
            target.Id,
            owners,
            adminLock,
            ct
        );
        if (ownerGuard.IsFailure)
            return ownerGuard;

        var deactivated = target.Deactivate(command.RequestedByUserId, DateTime.UtcNow);
        if (deactivated.IsFailure)
            return deactivated;

        // A5 (R12) — denylist + anuncio + revocación. Antes denylisteaba y revocaba pero NO anunciaba,
        // así que la pestaña abierta del usuario dado de baja se quedaba con la sesión muerta hasta su
        // siguiente request en vez de recibir el logout al instante.
        var revokedSessions = await accessCutoff.ForUserAsync(target, "admin_revoke", ct);
        // Los links pendientes no reviven al reactivar la cuenta (04 §3.5).
        await PendingPasswordResets.RevokeAsync(
            credentials,
            target.Id,
            DateTime.UtcNow,
            ResetRevocationReason.CancelledByOffice,
            command.RequestedByUserId,
            ct
        );

        await audit.AddAsync(
            AuthAuditLog.Record(
                command.TenantId,
                command.RequestedByUserId,
                AuthAuditAction.UserDeactivated,
                true,
                request.IpAddress,
                request.UserAgent,
                correlation.CorrelationId,
                targetType: "User",
                targetId: target.Id
            ),
            ct
        );
        await unitOfWork.SaveChangesAsync(ct);
        await bus.PublishAsync(
            new UserDeactivatedIntegrationEvent
            {
                TenantId = target.TenantId,
                UserId = target.Id,
                Email = target.Email,
                ActorType = target.ActorType.ToString(),
                CorrelationId = correlation.CorrelationId,
            }
        );
        if (revokedSessions > 0)
            await bus.PublishAsync(
                SessionEndedEvents.ForUser(
                    target.TenantId,
                    target.Id,
                    null,
                    "admin_revoke",
                    DateTime.UtcNow,
                    correlation.CorrelationId
                )
            );
        if (target.ActorType == UserActorType.CustomerPortal)
            await bus.PublishAsync(await portalAccounts.UsageAsync(target.TenantId, correlation.CorrelationId, ct));
        return Result.Success();
    }
}

// ---------------------------------------------------------------------------
// Reactivar usuario (consume asiento: valida límites del plan)
// ---------------------------------------------------------------------------

/// <summary>Solicitud para reactivar un usuario previamente desactivado (vuelve a consumir un asiento
/// del plan, salvo los usuarios de portal de cliente, que no cuentan como asiento del staff).</summary>
public sealed record ReactivateUserCommand(Guid TenantId, Guid TargetUserId, Guid RequestedByUserId);

/// <summary>Reactiva al usuario; valida asientos del plan salvo para usuarios de portal de cliente.</summary>
public static class ReactivateUserHandler
{
    public static async Task<Result> Handle(
        ReactivateUserCommand command,
        IUserRepository users,
        IInvitationRepository invitations,
        ITenantPlanLimitsStore planLimits,
        IAuthAuditWriter audit,
        IRequestContext request,
        ICorrelationContext correlation,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        PortalAccountLimitGuard portalAccounts,
        CancellationToken ct
    )
    {
        var target = await users.GetByIdAsync(command.TargetUserId, ct);
        if (target is null || target.TenantId != command.TenantId)
            return Result.Failure(new Error("User.NotFound", "User does not exist in this tenant."));

        if (target.IsActive)
            return Result.Success();

        var reactivable = target.EnsureCanBeReactivated();
        if (reactivable.IsFailure)
            return reactivable;

        // Los usuarios de portal de cliente NO consumen asiento del plan (mismo criterio que el alta:
        // CreateInvitation salta el seat guard para CustomerPortal). Reactivar uno no debe fallar por
        // el cupo de asientos del staff — si no, un portal desactivado quedaría atrapado en tenants
        // con los asientos llenos.
        if (target.ActorType != UserActorType.CustomerPortal)
        {
            var seatResult = await PlanGuard.EnsureSeatAvailableAsync(
                command.TenantId,
                planLimits,
                users,
                invitations,
                ct
            );
            if (seatResult.IsFailure)
                return seatResult;
        }
        // Inv. 08 F4: reactivar una cuenta de portal vuelve a ocupar plaza; si no, desactivar y reactivar esquiva el cupo.
        else if (
            await portalAccounts.CheckGrantAsync(
                command.TenantId,
                command.RequestedByUserId,
                "portal_reactivation",
                ct
            ) is
            { } full
        )
            return Result.Failure(full);

        var reactivated = target.Reactivate(DateTime.UtcNow);
        if (reactivated.IsFailure)
            return reactivated;

        await audit.AddAsync(
            AuthAuditLog.Record(
                command.TenantId,
                command.RequestedByUserId,
                AuthAuditAction.UserReactivated,
                true,
                request.IpAddress,
                request.UserAgent,
                correlation.CorrelationId,
                targetType: "User",
                targetId: target.Id
            ),
            ct
        );
        await unitOfWork.SaveChangesAsync(ct);
        await bus.PublishAsync(
            new UserReactivatedIntegrationEvent
            {
                TenantId = target.TenantId,
                UserId = target.Id,
                Email = target.Email,
                ActorType = target.ActorType.ToString(),
                CorrelationId = correlation.CorrelationId,
            }
        );
        if (target.ActorType == UserActorType.CustomerPortal)
            await bus.PublishAsync(await portalAccounts.UsageAsync(target.TenantId, correlation.CorrelationId, ct));
        return Result.Success();
    }
}

// ---------------------------------------------------------------------------
// Retirar usuario del tenant (offboard: estado terminal, corta acceso, dispara handover)
// ---------------------------------------------------------------------------

/// <summary>Retira (offboard) a un usuario: estado TERMINAL (no reversible). Corta sus sesiones y publica
/// el evento para que cada módulo reasigne su trabajo activo al sucesor. La reasignación real vive en los
/// consumidores de cada servicio (fases siguientes); aquí solo se fija el estado y se emite el evento.</summary>
public sealed record OffboardUserCommand(
    Guid TenantId,
    Guid TargetUserId,
    Guid RequestedByUserId,
    Guid? SuccessorUserId,
    OffboardingReason? Reason = null,
    string? ReasonNote = null
);

public static class OffboardUserHandler
{
    public const string OffboardedAvatarReason = "user_offboarded";

    public static async Task<Result> Handle(
        OffboardUserCommand command,
        IUserRepository users,
        ITenantAdminLock adminLock,
        OffboardingHygiene hygiene,
        IOffboardingRunRepository offboardingRuns,
        SessionAccessCutoff accessCutoff,
        AuthAuditTrail audit,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        IPlatformOwners owners,
        CancellationToken ct
    )
    {
        var target = await users.GetByIdAsync(command.TargetUserId, ct);
        if (target is null || target.TenantId != command.TenantId)
            return Result.Failure(new Error("User.NotFound", "User does not exist in this tenant."));

        var byOther = target.EnsureCanBeOffboardedBy(command.RequestedByUserId);
        if (byOther.IsFailure)
            return byOther;

        // Idempotente: ya retirado → no re-publica.
        if (target.Status == UserStatus.Offboarded)
            return Result.Success();

        var allowed = await EnsureAllowedAsync(target, users, adminLock, ct);
        if (allowed.IsFailure)
            return allowed;
        var ownerGuard = await PlatformOwnerGuard.EnsureCanRemoveAsync(
            command.TenantId,
            command.RequestedByUserId,
            target.Id,
            owners,
            adminLock,
            ct
        );
        if (ownerGuard.IsFailure)
            return ownerGuard;

        var successor = command.SuccessorUserId is { } successorId ? await users.GetByIdAsync(successorId, ct) : null;
        var details = OffboardingPolicy.PrepareDetails(
            target,
            command.RequestedByUserId,
            command.SuccessorUserId,
            successor,
            command.Reason,
            command.ReasonNote
        );
        if (details.IsFailure)
            return details;

        var offboard = target.Offboard(command.RequestedByUserId, DateTime.UtcNow);
        if (offboard.IsFailure)
            return offboard;

        // La foto de quien se va no se queda: se quita aquí y se pide su borrado tras guardar.
        var hadAvatar = target.AvatarFileId.HasValue;
        var removedAvatars = target.RemoveAvatar();

        // Corta el acceso al instante: mismo camino probado que Deactivate (A5: ahora también anuncia).
        var revokedSessions = await accessCutoff.ForUserAsync(target, "admin_revoke", ct);
        var cleaned = await hygiene.RunAsync(target, command.RequestedByUserId, ct);

        // Acuse por servicio: la corrida nace en la misma transacción que el evento, así todo acuse la encuentra.
        var run = OffboardingRun.Start(
            target.TenantId,
            target.Id,
            target.RemovedAtUtc ?? DateTime.UtcNow,
            details.Value,
            OffboardingParticipants.ExpectedSteps
        );
        if (run.IsFailure)
            return run;
        await offboardingRuns.AddAsync(run.Value, ct);

        await audit.RecordAsync(
            command.TenantId,
            command.RequestedByUserId,
            AuthAuditAction.UserOffboarded,
            true,
            ct,
            targetType: "User",
            targetId: target.Id,
            // El motivo y la nota quedan en la ficha (solo admins), no en la bitácora de seguridad.
            detailsJson: JsonSerializer.Serialize(
                new
                {
                    mfaCleared = cleaned.MfaCleared,
                    cancelledInvitations = cleaned.CancelledInvitations,
                    successorUserId = command.SuccessorUserId,
                }
            )
        );
        await unitOfWork.SaveChangesAsync(ct);
        await bus.PublishAsync(
            new UserOffboardedIntegrationEvent
            {
                TenantId = target.TenantId,
                UserId = target.Id,
                Email = target.Email,
                ActorType = target.ActorType.ToString(),
                OffboardedByUserId = command.RequestedByUserId,
                SuccessorUserId = command.SuccessorUserId,
                RemovedAtUtc = target.RemovedAtUtc ?? DateTime.UtcNow,
                CorrelationId = audit.CorrelationId,
            }
        );
        if (revokedSessions > 0)
            await bus.PublishAsync(
                SessionEndedEvents.ForUser(
                    target.TenantId,
                    target.Id,
                    null,
                    "admin_revoke",
                    DateTime.UtcNow,
                    audit.CorrelationId
                )
            );

        var avatarDeletion = UserAvatarMessages.FilesDeletionRequested(
            target,
            removedAvatars,
            OffboardedAvatarReason,
            audit.CorrelationId
        );
        if (avatarDeletion is not null)
            await bus.PublishAsync(avatarDeletion);
        if (hadAvatar)
            await bus.PublishAsync(UserAvatarMessages.ProfileUpdated(target, audit.CorrelationId));

        return Result.Success();
    }

    // El conteo de admins va bajo el candado del tenant.
    private static async Task<Result> EnsureAllowedAsync(
        User target,
        IUserRepository users,
        ITenantAdminLock adminLock,
        CancellationToken ct
    )
    {
        var belongs = OffboardingPolicy.EnsureBelongsToTheOffice(target);
        if (belongs.IsFailure || !OffboardingPolicy.ReducesActiveAdmins(target))
            return belongs;

        await adminLock.AcquireAsync(target.TenantId, ct);
        return OffboardingPolicy.EnsureAnotherAdminRemains(await users.CountActiveAdminsAsync(target.TenantId, ct));
    }
}

// ---------------------------------------------------------------------------
// Perfil propio (nombre, apellido, zona horaria)
// ---------------------------------------------------------------------------

/// <summary>Solicitud del propio usuario para actualizar su perfil: nombre, apellido y zona horaria.</summary>
public sealed record UpdateMyProfileCommand(Guid UserId, string Name, string LastName, string? TimeZoneId);

/// <summary>Aplica los cambios de perfil y zona horaria del usuario y deja constancia en la auditoría.</summary>
public static class UpdateMyProfileHandler
{
    public static async Task<Result> Handle(
        UpdateMyProfileCommand command,
        IUserRepository users,
        IAuthAuditWriter audit,
        IRequestContext request,
        ICorrelationContext correlation,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var user = await users.GetByIdAsync(command.UserId, ct);
        if (user is null || !user.IsActive)
            return Result.Failure(new Error("User.NotFound", "User does not exist."));

        var before = (user.Name, user.LastName, user.TimeZoneId);

        var profileResult = user.UpdateProfile(command.Name, command.LastName);
        if (profileResult.IsFailure)
            return profileResult;

        var timeZoneResult = user.SetTimeZone(command.TimeZoneId);
        if (timeZoneResult.IsFailure)
            return timeZoneResult;

        // Compara ya normalizado: un nombre con espacios o la misma zona no cuentan como cambio.
        var profileChanged = before != (user.Name, user.LastName, user.TimeZoneId);

        await audit.AddAsync(
            AuthAuditLog.Record(
                user.TenantId,
                user.Id,
                AuthAuditAction.UserProfileUpdated,
                true,
                request.IpAddress,
                request.UserAgent,
                correlation.CorrelationId
            ),
            ct
        );
        await unitOfWork.SaveChangesAsync(ct);
        // Foto del perfil: sale solo si cambió el nombre o la zona. El idioma no se toca aquí.
        if (profileChanged)
            await bus.PublishAsync(UserAvatarMessages.ProfileUpdated(user, correlation.CorrelationId));
        return Result.Success();
    }
}

// ---------------------------------------------------------------------------
// Asignación de roles (reemplaza el conjunto; invalida permisos de JWT viejos)
// ---------------------------------------------------------------------------

/// <summary>Solicitud para reemplazar el conjunto de roles de un usuario (invalida los permisos de los JWT anteriores).</summary>
public sealed record AssignUserRolesCommand(
    Guid TenantId,
    Guid TargetUserId,
    IReadOnlyList<Guid> RoleIds,
    Guid AssignedByUserId
);

/// <summary>Valida y reemplaza los roles del usuario, incrementa su versión de permisos y publica el evento de cambio.</summary>
public static class AssignUserRolesHandler
{
    public static async Task<Result> Handle(
        AssignUserRolesCommand command,
        IUserRepository users,
        IRoleRepository roles,
        ITenantAdminLock adminLock,
        SessionAccessCutoff accessCutoff,
        IAuthAuditWriter audit,
        IRequestContext request,
        ICorrelationContext correlation,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        IPlatformOwners owners,
        CancellationToken ct
    )
    {
        // RBAC hardening follow-up: guardarraíl anti-auto-escalada — nada más lo frenaba
        // explícitamente (solo RolePermissionGuard/IsDangerous, indirecto). Mismo código
        // "User.SelfAction" que ya usa DeactivateUserHandler para el mismo tipo de acción
        // (admin actuando sobre sí mismo). Corre antes de cualquier acceso a datos.
        if (command.TargetUserId == command.AssignedByUserId)
            return Result.Failure(new Error("User.SelfAction", "You cannot change your own role assignment."));

        var target = await users.GetByIdAsync(command.TargetUserId, ct);
        if (target is null || target.TenantId != command.TenantId)
            return Result.Failure(new Error("User.NotFound", "User does not exist in this tenant."));

        var ownerProtected = target.EnsureAccessCanBeChanged();
        if (ownerProtected.IsFailure)
            return ownerProtected;

        var requestedIds = command.RoleIds?.Distinct().ToList() ?? [];
        var tenantRoles = await roles.GetByIdsAsync(command.TenantId, requestedIds, ct);
        if (tenantRoles.Count != requestedIds.Count)
            return Result.Failure(new Error("Role.NotFound", "One or more roles do not exist in this tenant."));

        if (tenantRoles.Any(role => !role.IsActive))
            return Result.Failure(new Error("Role.Inactive", "One or more roles are inactive."));

        // Oficina de plataforma: un no Owner no toca a un Owner y el rol Owner va por su endpoint.
        var ownerGuard = await PlatformOwnerGuard.EnsureCanManageAsync(
            command.TenantId,
            command.AssignedByUserId,
            target.Id,
            owners,
            ct
        );
        if (ownerGuard.IsFailure)
            return ownerGuard;
        var ownerUnchanged = await PlatformOwnerGuard.EnsureOwnerUnchangedAsync(
            command.TenantId,
            target.Id,
            tenantRoles,
            owners,
            ct
        );
        if (ownerUnchanged.IsFailure)
            return ownerUnchanged;

        // Quitar el rol de administrador quita también el cargo, y darlo lo da.
        var actorType = target.OfficeActorTypeFor(
            tenantRoles.Any(role => role.MakesOfficeAdministrator(target.ActorType))
        );
        var actorTypeChanges = actorType != target.ActorType;
        if (actorTypeChanges)
        {
            var administratorGuard = await EnsureAdministratorCanChangeAsync(command, target, users, adminLock, ct);
            if (administratorGuard.IsFailure)
                return administratorGuard;
        }

        // Catálogo cargado siempre: lo necesita el guard de actor type
        // y, ahora, el cálculo de PermissionCodes del evento publicado más abajo.
        var catalog = await roles.GetPermissionsCatalogAsync(ct);

        // Fase A1 + Fase 2 (Actor_Type_Authorization_Layers_Plan.md): ningún usuario debe terminar
        // con un permiso fuera de su actor type colado por un rol mal asignado, en cualquier
        // sentido (ver ActorTypeRoleGuard).
        var actorTypeGuard = ActorTypeRoleGuard.ValidateRolesForActorType(actorType, tenantRoles, catalog);
        if (actorTypeGuard.IsFailure)
            return actorTypeGuard;

        // A4 (§27) — el techo también acá: hasta ahora asignar un rol no revalidaba nada del techo,
        // así que un rol custom con un permiso que dejó de ser concedible (el catálogo lo marcó
        // PlatformOnly, peligroso o reservado después de crearlo) seguía repartiéndolo a usuarios
        // nuevos. Solo la mitad DURA: el tier y el módulo no se miden acá a propósito, porque una
        // configuración anterior a un downgrade tiene que quedar dormida, no volver el rol
        // inasignable (§27, opción híbrida). Los roles de sistema quedan fuera: los siembra la
        // plataforma y el bundle raíz de Tenant Admin incluye permisos peligrosos por diseño.
        var ceilingGuard = PermissionCeiling.ValidateRolesNeverGrantable(tenantRoles, catalog, command.TenantId);
        if (ceilingGuard.IsFailure)
            return ceilingGuard;

        // Después de todas las validaciones: Wolverine guarda lo cambiado aunque se devuelva un rechazo.
        var changed = target.ChangeOfficeActorType(actorType);
        if (changed.IsFailure)
            return changed;

        await roles.ReplaceUserRolesAsync(target.Id, requestedIds, command.AssignedByUserId, ct);
        target.BumpPermissionsVersion();

        // El token vigente lleva el tipo de actor anterior: se corta para que no siga mandando.
        var revokedSessions = actorTypeChanges ? await accessCutoff.ForUserAsync(target, "admin_revoke", ct) : 0;

        // The user's own deny layer still applies after a role change: effective = roles − denies.
        var deniedPermissionIds = await roles.GetDeniedPermissionIdsAsync(target.Id, ct);

        await audit.AddAsync(
            AuthAuditLog.Record(
                command.TenantId,
                command.AssignedByUserId,
                AuthAuditAction.UserRolesChanged,
                true,
                request.IpAddress,
                request.UserAgent,
                correlation.CorrelationId,
                targetType: "User",
                targetId: target.Id,
                detailsJson: System.Text.Json.JsonSerializer.Serialize(
                    new { roles = tenantRoles.Select(role => role.Name) }
                )
            ),
            ct
        );
        await unitOfWork.SaveChangesAsync(ct);
        await bus.PublishAsync(
            new UserRolesChangedIntegrationEvent
            {
                TenantId = target.TenantId,
                UserId = target.Id,
                PermissionsVersion = target.PermissionsVersion,
                RoleNames = tenantRoles.Select(role => role.Name).ToArray(),
                RoleIds = tenantRoles.Select(role => role.Id).ToArray(),
                PermissionCodes = UserAccessResolver.ResolveEffectivePermissionCodes(
                    tenantRoles,
                    catalog,
                    deniedPermissionIds
                ),
                ActorType = target.ActorType.ToString(),
                CorrelationId = correlation.CorrelationId,
            }
        );
        if (revokedSessions > 0)
            await bus.PublishAsync(
                SessionEndedEvents.ForUser(
                    target.TenantId,
                    target.Id,
                    null,
                    "admin_revoke",
                    DateTime.UtcNow,
                    correlation.CorrelationId
                )
            );
        return Result.Success();
    }

    /// <summary>El cargo de administrador solo lo da o lo quita otro administrador, y la oficina nunca
    /// se queda sin ninguno activo.</summary>
    private static async Task<Result> EnsureAdministratorCanChangeAsync(
        AssignUserRolesCommand command,
        User target,
        IUserRepository users,
        ITenantAdminLock adminLock,
        CancellationToken ct
    )
    {
        var caller = await users.GetByIdAsync(command.AssignedByUserId, ct);
        if (caller?.ActorType is not (UserActorType.TenantAdmin or UserActorType.PlatformAdmin))
            return Result.Failure(
                new Error("User.Hierarchy", "Only an administrator can give or remove the administrator role.")
            );

        if (target.ActorType != UserActorType.TenantAdmin || !target.IsActive)
            return Result.Success();

        // Bajo el candado de la oficina: dos cambios a la vez no pueden contar el mismo número.
        await adminLock.AcquireAsync(command.TenantId, ct);
        return await users.CountActiveAdminsAsync(command.TenantId, ct) <= 1
            ? Result.Failure(new Error("User.LastAdmin", "You cannot remove the last active administrator."))
            : Result.Success();
    }
}
