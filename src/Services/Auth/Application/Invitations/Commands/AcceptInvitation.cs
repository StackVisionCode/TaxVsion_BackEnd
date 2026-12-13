using System.Text.Json;
using BuildingBlocks.Common;
using BuildingBlocks.Messaging.AuthIntegrationEvents;
using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using Microsoft.Extensions.Options;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Application.ApplicationAccess.PortalAccounts;
using TaxVision.Auth.Application.Common;
using TaxVision.Auth.Application.Operators.Commands;
using TaxVision.Auth.Application.Users;
using TaxVision.Auth.Domain.Audit;
using TaxVision.Auth.Domain.Invitations;
using TaxVision.Auth.Domain.Roles;
using TaxVision.Auth.Domain.Tenants;
using TaxVision.Auth.Domain.Users;
using Wolverine;

namespace TaxVision.Auth.Application.Invitations.Commands;

public sealed record AcceptInvitationCommand(string InvitationToken, string Name, string LastName, string Password);

public static class AcceptInvitationHandler
{
    private static readonly Error InvalidInvitation = new(
        "Auth.InvalidInvitation",
        "Invitation is invalid or expired."
    );

    // 429 propio: con el mismo "invalid or expired" una oficina entera detrás de una IP veía su link
    // válido rechazado sin pista de que solo tenía que esperar. No revela nada sobre el token.
    private static readonly Error InvitationAcceptThrottled = new(
        "Auth.InvitationAcceptThrottled",
        "Too many attempts from your network. Please wait a few minutes and try again."
    );

    /// <summary>Fase 18 — throttle por IP (20/hora, protege contra guessing masivo del token) y
    /// límite de intentos por invitación (Invitation.MaxAcceptAttempts=5, protege una invitación
    /// puntual de intentos repetidos de canje una vez que el token ya coincidió).</summary>
    public static async Task<Result<UserResponse>> Handle(
        AcceptInvitationCommand command,
        IInvitationRepository invitations,
        IInvitationTokenService tokens,
        IUserRepository users,
        ITenantRegistry tenants,
        IPasswordHasher passwordHasher,
        IRoleRepository roles,
        ILoginThrottler throttler,
        IAuthAuditWriter audit,
        IRequestContext request,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        ICorrelationContext correlation,
        ApplicationAccessGate applicationAccess,
        PortalAccountLimitGuard portalAccounts,
        IOptions<PlatformAuditOptions> auditOptions,
        IBreachedPasswordCheck breached,
        CancellationToken ct
    )
    {
        if (await throttler.GetInvitationAcceptRetryAfterAsync(request.IpAddress, ct) is { } retryAfter)
            return Result.Failure<UserResponse>(InvitationAcceptThrottled.WithRetryAfter(retryAfter));
        await throttler.RegisterInvitationAcceptAttemptAsync(request.IpAddress, ct);

        var tokenHash = tokens.Hash(command.InvitationToken);
        var invitation = await invitations.GetByTokenHashAsync(tokenHash, ct);
        if (invitation is null || !invitation.MatchesTokenHash(tokenHash))
            return Result.Failure<UserResponse>(InvalidInvitation);

        if (invitation.AcceptAttempts >= Invitation.MaxAcceptAttempts)
            return Result.Failure<UserResponse>(InvalidInvitation);

        if (invitation.Status == InvitationStatus.Accepted && invitation.AcceptedByUserId is Guid existingUserId)
        {
            // Reintento del mismo alta: solo con la contraseña que se eligió. Un enlace viejo no muestra la cuenta.
            var existing = await users.GetByIdAsync(existingUserId, ct);
            if (existing is not null && passwordHasher.Verify(command.Password, existing.PasswordHash))
                return Result.Success(ToResponse(existing));
            return Result.Failure<UserResponse>(InvalidInvitation);
        }

        var now = DateTime.UtcNow;
        if (invitation.MarkExpired(now))
        {
            await unitOfWork.SaveChangesAsync(ct);
            return Result.Failure<UserResponse>(
                new Error("Auth.InvalidInvitation", "Invitation is invalid or expired.")
            );
        }

        if (invitation.Status != InvitationStatus.Pending)
        {
            return Result.Failure<UserResponse>(
                new Error("Auth.InvalidInvitation", "Invitation is invalid or expired.")
            );
        }

        var tenant = await tenants.GetByIdAsync(invitation.TenantId, ct);
        if (tenant is null || !tenant.IsActive)
        {
            return Result.Failure<UserResponse>(new Error("Tenant.Inactive", "Tenant does not exist or is inactive."));
        }

        var passwordResult = PasswordPolicy.Validate(command.Password, invitation.Email);
        if (passwordResult.IsSuccess && await breached.IsBreachedAsync(command.Password, ct))
            passwordResult = Result.Failure(PasswordPolicy.TooCommon);
        if (passwordResult.IsFailure)
        {
            invitation.RegisterAcceptAttempt();
            await unitOfWork.SaveChangesAsync(ct);
            return Result.Failure<UserResponse>(passwordResult.Error);
        }

        if (await users.EmailExistsAsync(invitation.TenantId, invitation.Email, invitation.AccountKind, ct))
        {
            invitation.RegisterAcceptAttempt();
            await unitOfWork.SaveChangesAsync(ct);
            return Result.Failure<UserResponse>(
                new Error("User.EmailConflict", "Email is already registered in this tenant.")
            );
        }

        // Inv. 08 F4: comprobación final del cupo de clientes con acceso (la invitación ya ocupa su plaza).
        if (
            invitation.ActorType == UserActorType.CustomerPortal
            && await portalAccounts.CheckAcceptAsync(invitation.TenantId, null, ct) is { } full
        )
            return Result.Failure<UserResponse>(full);

        // Portal u operador con nombre registrado: manda el de la invitación, no el del body (el front solo lo muestra).
        var (name, lastName) = invitation.HasLockedName
            ? (invitation.InviteeFirstName!, invitation.InviteeLastName!)
            : (command.Name, command.LastName);
        var userResult = User.Register(
            invitation.TenantId,
            name,
            lastName,
            invitation.Email,
            passwordHasher.Hash(command.Password),
            invitation.ActorType,
            invitation.CustomerId
        );
        if (userResult.IsFailure)
            return Result.Failure<UserResponse>(userResult.Error);

        var user = userResult.Value;

        // El token llegó al buzón del invitado: el email queda verificado.
        user.VerifyEmail();

        var acceptResult = invitation.Accept(user.Id, now);
        if (acceptResult.IsFailure)
            return Result.Failure<UserResponse>(acceptResult.Error);

        await users.AddAsync(user, ct);

        // Roles RBAC: los indicados en la invitación o el rol de sistema del actor. Los de la
        // invitación se revalidan acá, no se aplican tal cual: entre invitar y aceptar el rol pudo
        // desactivarse, borrarse o dejar de ser válido para este actor type.
        var roleIds = await RevalidateInvitationRolesAsync(invitation, roles, ct);
        if (roleIds.Count == 0)
        {
            var systemRoleName = invitation.ActorType switch
            {
                UserActorType.TenantAdmin => Role.SystemTenantAdmin,
                UserActorType.TenantEmployee => Role.SystemEmployee,
                UserActorType.CustomerPortal => Role.SystemCustomerPortal,
                _ => null,
            };
            if (systemRoleName is not null)
            {
                var systemRole = await roles.GetSystemRoleAsync(invitation.TenantId, systemRoleName, ct);
                if (systemRole is not null)
                    roleIds = [systemRole.Id];
            }
        }

        UserRolesChangedIntegrationEvent? rolesChanged = null;
        if (roleIds.Count > 0)
        {
            await roles.ReplaceUserRolesAsync(user.Id, roleIds, invitation.InvitedByUserId, ct);
            var deniedIds = PermissionCatalog.InitialDeniesFor(user.ActorType).Select(PermissionCatalog.IdOf).ToList();
            if (deniedIds.Count > 0)
                await roles.ReplaceUserDeniesAsync(
                    user.Id,
                    deniedIds.Select(id => new PermissionDenyInput(id, "Off by default")).ToList(),
                    null,
                    ct
                );
            user.BumpPermissionsVersion();

            // RBAC Fase 7/7.5: sin esto, un usuario dado de alta por invitación nunca tenía fila
            // en UserPermissionsProjection de ningún servicio (ni tampoco PermissionsVersion > 0,
            // que es justo lo que PermissionsBackfillService exige para repararlo después) —
            // ProjectionPermissionsSource lo rechaza en frío en TODO endpoint [HasPermission],
            // para siempre, porque nada vuelve a tocar su versión salvo una reasignación manual
            // de roles. Publicar el mismo evento que AssignUserRolesHandler ya usa lo deja bien
            // desde el alta, sin depender del backfill de arranque de Auth.
            var tenantRoles = await roles.GetByIdsAsync(invitation.TenantId, roleIds, ct);
            var catalog = await roles.GetPermissionsCatalogAsync(ct);

            rolesChanged = new UserRolesChangedIntegrationEvent
            {
                TenantId = user.TenantId,
                UserId = user.Id,
                PermissionsVersion = user.PermissionsVersion,
                RoleNames = tenantRoles.Select(role => role.Name).ToArray(),
                RoleIds = tenantRoles.Select(role => role.Id).ToArray(),
                PermissionCodes = UserAccessResolver.ResolveEffectivePermissionCodes(tenantRoles, catalog, deniedIds),
                ActorType = user.ActorType.ToString(),
                CorrelationId = correlation.CorrelationId,
            };

            // Ya quedó reparado acá mismo — que PermissionsBackfillService no lo vuelva a
            // reprocesar (y republicar) en cada arranque de Auth de ahí en adelante.
            user.MarkPermissionsBackfilled(now);
        }

        // V2-F1-L10: el operador que acepta deja su registro de auditoría de plataforma.
        PlatformOperatorActionRecordedIntegrationEvent? operatorAccepted = null;
        if (user.ActorType == UserActorType.PlatformAdmin)
        {
            var operatorAudit = OperatorInvitationHandlers.BuildAudit(
                auditOptions.Value,
                user.Id,
                request,
                correlation,
                OperatorInvitationHandlers.AcceptedAction,
                invitation.Id,
                null,
                new { roleIds }
            );
            if (operatorAudit.IsFailure)
                return Result.Failure<UserResponse>(operatorAudit.Error);
            operatorAccepted = operatorAudit.Value;
        }

        await audit.AddAsync(
            AuthAuditLog.Record(
                invitation.TenantId,
                user.Id,
                AuthAuditAction.InvitationAccepted,
                true,
                request.IpAddress,
                request.UserAgent,
                correlation.CorrelationId,
                targetType: "Invitation",
                targetId: invitation.Id
            ),
            ct
        );
        await unitOfWork.SaveChangesAsync(ct);

        // Tras guardar: la transacción de Wolverine sigue abierta, así que sigue siendo atómico (BB-16).
        if (rolesChanged is not null)
            await bus.PublishAsync(rolesChanged);
        await bus.PublishAsync(
            new UserRegisteredIntegrationEvent
            {
                UserId = user.Id,
                TenantId = user.TenantId,
                Email = user.Email,
                ActorType = user.ActorType.ToString(),
                CustomerId = user.CustomerId,
                Name = user.Name,
                LastName = user.LastName,
                CorrelationId = correlation.CorrelationId,
            }
        );
        if (user.ActorType == UserActorType.CustomerPortal)
            await bus.PublishAsync(await portalAccounts.UsageAsync(user.TenantId, correlation.CorrelationId, ct));
        if (operatorAccepted is not null)
            await bus.PublishAsync(operatorAccepted);

        return Result.Success(
            ToResponse(user) with
            {
                ClientApplications = await ClientApplicationsAsync(user, applicationAccess, ct),
            }
        );
    }

    // A6: el CRM manda al portal solo si está disponible; con solo la app dice «abre la app».
    private static async Task<IReadOnlyList<string>?> ClientApplicationsAsync(
        User user,
        ApplicationAccessGate applicationAccess,
        CancellationToken ct
    )
    {
        if (user.ActorType != UserActorType.CustomerPortal)
            return null;
        var access = await applicationAccess.AccessForAsync(user.TenantId, ct);
        var available = await applicationAccess.AvailableAsync(access, includeGrace: true, ct);
        return available
            .Where(application => Array.IndexOf(ClientApplicationCodes.ClientApplications, application) >= 0)
            .Select(ClientApplicationCodes.Code)
            .ToList();
    }

    /// <summary>
    /// Los roles que la invitación pedía, filtrados a los que siguen siendo asignables: del mismo
    /// tenant, activos y coherentes con el actor type de la invitación. Si no sobrevive ninguno, el
    /// caller cae al rol de sistema — nunca se deja al usuario sin ningún rol.
    /// </summary>
    private static async Task<List<Guid>> RevalidateInvitationRolesAsync(
        Invitation invitation,
        IRoleRepository roles,
        CancellationToken ct
    )
    {
        var requested = ResolveInvitationRoleIds(invitation);
        if (requested.Count == 0)
            return [];

        var tenantRoles = await roles.GetByIdsAsync(invitation.TenantId, requested, ct);
        var catalog = await roles.GetPermissionsCatalogAsync(ct);
        var valid = new List<Guid>();
        foreach (var role in tenantRoles.Where(role => role.IsActive))
        {
            var permissionIds = role.Permissions.Select(link => link.PermissionId).ToList();
            if (
                ActorTypeRoleGuard
                    .ValidatePermissionsForActorType(invitation.ActorType, permissionIds, catalog)
                    .IsFailure
            )
                continue;

            // A4 (§27, R8) — el techo duro se revalida al aceptar, no solo al invitar: entre las dos
            // cosas pueden pasar días y el catálogo puede haber marcado un permiso como reservado a
            // la plataforma. Acá se descarta el rol (no se falla el alta): la invitación es válida y
            // el usuario cae al rol de sistema, el mismo criterio que el resto de este método.
            if (PermissionCeiling.ValidateRolesNeverGrantable([role], catalog, invitation.TenantId).IsFailure)
                continue;

            valid.Add(role.Id);
        }
        return valid;
    }

    private static List<Guid> ResolveInvitationRoleIds(Invitation invitation)
    {
        if (string.IsNullOrWhiteSpace(invitation.RoleIdsJson))
            return [];

        try
        {
            return JsonSerializer.Deserialize<List<Guid>>(invitation.RoleIdsJson) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static UserResponse ToResponse(User user) =>
        new(user.Id, user.TenantId, user.Name, user.LastName, user.Email, user.ActorType, user.CustomerId);
}
