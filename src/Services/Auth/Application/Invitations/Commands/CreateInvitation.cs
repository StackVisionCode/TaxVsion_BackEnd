using System.Net.Mail;
using System.Text.Json;
using BuildingBlocks.Common;
using BuildingBlocks.Messaging.AuthIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using BuildingBlocks.Tenancy;
using Microsoft.Extensions.Options;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Application.ApplicationAccess.PortalAccounts;
using TaxVision.Auth.Application.Common;
using TaxVision.Auth.Domain.Audit;
using TaxVision.Auth.Domain.Invitations;
using TaxVision.Auth.Domain.Roles;
using TaxVision.Auth.Domain.Users;
using Wolverine;

namespace TaxVision.Auth.Application.Invitations.Commands;

/// <summary>Opciones de invitaciones. En producción ReturnRawToken debe ser false.</summary>
public sealed class InvitationOptions
{
    public const string SectionName = "Invitations";

    /// <summary>Solo para desarrollo: incluye el token en claro en la respuesta HTTP.</summary>
    public bool ReturnRawToken { get; set; }

    public int ValidityDays { get; set; } = 7;
}

public sealed record CreateInvitationCommand(
    Guid InvitedByUserId,
    Guid TenantId,
    string Email,
    UserActorType ActorType,
    Guid? CustomerId,
    IReadOnlyList<Guid>? RoleIds = null,
    string? InviteeFirstName = null,
    string? InviteeLastName = null
);

public sealed record CreateInvitationResponse(
    Guid InvitationId,
    Guid TenantId,
    string Email,
    UserActorType ActorType,
    Guid? CustomerId,
    string? InvitationToken,
    DateTime ExpiresAtUtc
);

public static class CreateInvitationHandler
{
    public static async Task<Result<CreateInvitationResponse>> Handle(
        CreateInvitationCommand command,
        IUserRepository users,
        ITenantRegistry tenants,
        IInvitationRepository invitations,
        IInvitationTokenService tokens,
        IAccountTokenProtector tokenProtector,
        IRoleRepository roles,
        ITenantPlanLimitsStore planLimits,
        IAuthAuditWriter audit,
        IRequestContext request,
        ICorrelationContext correlation,
        IOptions<InvitationOptions> options,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        ApplicationAccessGate applicationAccess,
        PortalAccountLimitGuard portalAccounts,
        CancellationToken ct
    )
    {
        var inviter = await users.GetByIdAsync(command.InvitedByUserId, ct);
        if (inviter is null || !inviter.IsActive)
        {
            return Result.Failure<CreateInvitationResponse>(
                new Error("Invitation.Forbidden", "Inviter is not authorized.")
            );
        }

        if (!CanInvite(inviter, command))
        {
            return Result.Failure<CreateInvitationResponse>(
                new Error("Invitation.Forbidden", "This actor cannot create the requested invitation.")
            );
        }

        // Invitar a otro administrador es delegar el control del tenant: exige roles.manage
        // EFECTIVA (roles menos denies), no solo ser TenantAdmin. Sin esto, un admin al que le
        // quitaron roles.manage se lo devolvía a sí mismo invitando una segunda cuenta de admin.
        if (
            command.ActorType == UserActorType.TenantAdmin
            && inviter.ActorType != UserActorType.PlatformAdmin
            && !(await roles.GetEffectivePermissionCodesAsync(inviter.Id, ct)).Contains(
                PermissionCatalog.RolesManage,
                StringComparer.OrdinalIgnoreCase
            )
        )
        {
            return Result.Failure<CreateInvitationResponse>(
                new Error("Invitation.Forbidden", "Inviting an administrator requires the roles.manage permission.")
            );
        }

        var tenant = await tenants.GetByIdAsync(command.TenantId, ct);
        if (tenant is null || !tenant.IsActive)
        {
            return Result.Failure<CreateInvitationResponse>(
                new Error("Tenant.Inactive", "Target tenant does not exist or is inactive.")
            );
        }

        var normalizedEmail = command.Email?.Trim().ToLowerInvariant() ?? string.Empty;
        if (
            !MailAddress.TryCreate(normalizedEmail, out var parsedEmail)
            || !string.Equals(parsedEmail.Address, normalizedEmail, StringComparison.OrdinalIgnoreCase)
        )
        {
            return Result.Failure<CreateInvitationResponse>(
                new Error("Invitation.Email", "Invitation email is invalid.")
            );
        }

        // El email es único por tipo de cuenta: un cliente del portal puede ser invitado como empleado.
        var accountKind = UserAccountKinds.Of(command.ActorType);
        if (await users.EmailExistsAsync(command.TenantId, normalizedEmail, accountKind, ct))
        {
            return Result.Failure<CreateInvitationResponse>(
                new Error("User.EmailConflict", "Email is already registered in this tenant.")
            );
        }

        if (await invitations.HasPendingAsync(command.TenantId, normalizedEmail, accountKind, ct))
        {
            return Result.Failure<CreateInvitationResponse>(
                new Error(
                    "Invitation.PendingConflict",
                    "A pending invitation already exists for this email and tenant."
                )
            );
        }

        // D8 (Inv. 08): la invitación de portal por esta entrada pasa las mismas reglas que la de Customer.
        if (command.ActorType == UserActorType.CustomerPortal)
        {
            var portal = await EnsurePortalInvitationAllowedAsync(
                command,
                inviter.Id,
                applicationAccess,
                portalAccounts,
                ct
            );
            if (portal is not null)
                return Result.Failure<CreateInvitationResponse>(portal);
        }

        // Límites del plan: los usuarios del portal cliente no consumen asientos.
        if (command.ActorType != UserActorType.CustomerPortal)
        {
            var seatResult = await PlanGuard.EnsureSeatAvailableAsync(
                command.TenantId,
                planLimits,
                users,
                invitations,
                ct
            );
            if (seatResult.IsFailure)
                return Result.Failure<CreateInvitationResponse>(seatResult.Error);
        }

        // Roles a asignar al aceptar (deben existir en el tenant y estar activos).
        string? roleIdsJson = null;
        if (command.RoleIds is { Count: > 0 })
        {
            var requestedIds = command.RoleIds.Distinct().ToList();
            var tenantRoles = await roles.GetByIdsAsync(command.TenantId, requestedIds, ct);
            if (tenantRoles.Count != requestedIds.Count || tenantRoles.Any(role => !role.IsActive))
            {
                return Result.Failure<CreateInvitationResponse>(
                    new Error("Role.NotFound", "One or more roles do not exist in this tenant.")
                );
            }

            // El rol Platform Owner solo se concede por su endpoint, nunca al invitar.
            var ownerGuard = PlatformOwnerGuard.EnsureNotOwnerRole(tenantRoles);
            if (ownerGuard.IsFailure)
                return Result.Failure<CreateInvitationResponse>(ownerGuard.Error);

            // Fase A1 + Fase 2 (Actor_Type_Authorization_Layers_Plan.md): si se invita con roles
            // explícitos, esos roles no pueden colar permisos fuera del actor type invitado, en
            // cualquier sentido (ver ActorTypeRoleGuard). El flujo de invitación disparado por
            // Customer (CustomerPortalInvitationRequestedConsumer) nunca pasa RoleIds, así que cae
            // siempre en el rol de sistema portal-safe.
            var catalog = await roles.GetPermissionsCatalogAsync(ct);
            var actorTypeGuard = ActorTypeRoleGuard.ValidateRolesForActorType(command.ActorType, tenantRoles, catalog);
            if (actorTypeGuard.IsFailure)
                return Result.Failure<CreateInvitationResponse>(actorTypeGuard.Error);

            // A4 (§27) — mismo techo duro que al asignar roles: invitar era el otro camino que no lo
            // revalidaba, y una invitación puede aceptarse días después. Solo la mitad dura (no el
            // plan): la configuración dormida por un downgrade no debe bloquear el alta.
            var ceilingGuard = PermissionCeiling.ValidateRolesNeverGrantable(tenantRoles, catalog, command.TenantId);
            if (ceilingGuard.IsFailure)
                return Result.Failure<CreateInvitationResponse>(ceilingGuard.Error);

            roleIdsJson = JsonSerializer.Serialize(requestedIds);
        }

        var token = tokens.Generate();
        var expiresAtUtc = DateTime.UtcNow.AddDays(options.Value.ValidityDays);
        var result = Invitation.Create(
            command.TenantId,
            normalizedEmail,
            command.ActorType,
            command.CustomerId,
            inviter.Id,
            token.TokenHash,
            expiresAtUtc,
            roleIdsJson
        );
        if (result.IsFailure)
            return Result.Failure<CreateInvitationResponse>(result.Error);

        // V2-F1-L10: nombre del invitado opcional (alta de operadores).
        if (command.InviteeFirstName is not null || command.InviteeLastName is not null)
            result.Value.RecordInviteeName(command.InviteeFirstName, command.InviteeLastName);
        result.Value.MarkSent();
        await invitations.AddAsync(result.Value, ct);

        await audit.AddAsync(
            AuthAuditLog.Record(
                command.TenantId,
                inviter.Id,
                AuthAuditAction.InvitationCreated,
                true,
                request.IpAddress,
                request.UserAgent,
                correlation.CorrelationId,
                targetType: "Invitation",
                targetId: result.Value.Id
            ),
            ct
        );
        await unitOfWork.SaveChangesAsync(ct);
        var tokenFields = tokenProtector.Seal(
            AuthTokenPayloadSchemas.Invitation,
            AuthTokenPayloadSchemas.InvitationBinding(command.TenantId, result.Value.Id),
            token.RawToken
        );
        await bus.PublishAsync(
            new InvitationCreatedIntegrationEvent
            {
                TenantId = command.TenantId,
                InvitationId = result.Value.Id,
                Email = normalizedEmail,
                ActorType = command.ActorType.ToString(),
                RawToken = tokenFields.RawToken,
                ProtectedToken = tokenFields.ProtectedToken,
                ExpiresAtUtc = expiresAtUtc,
                TenantName = tenant.Name,
                TenantSubdomain = tenant.SubDomain,
                InviterName = $"{inviter.Name} {inviter.LastName}",
                CorrelationId = correlation.CorrelationId,
            }
        );
        if (command.ActorType == UserActorType.CustomerPortal)
            await bus.PublishAsync(await portalAccounts.UsageAsync(command.TenantId, correlation.CorrelationId, ct));

        return Result.Success(
            new CreateInvitationResponse(
                result.Value.Id,
                result.Value.TenantId,
                result.Value.Email,
                result.Value.ActorType,
                result.Value.CustomerId,
                options.Value.ReturnRawToken ? token.RawToken : null,
                result.Value.ExpiresAtUtc
            )
        );
    }

    // APP-018 (portal o app) y cupo de clientes con acceso.
    private static async Task<Error?> EnsurePortalInvitationAllowedAsync(
        CreateInvitationCommand command,
        Guid inviterId,
        ApplicationAccessGate applicationAccess,
        PortalAccountLimitGuard portalAccounts,
        CancellationToken ct
    ) =>
        await applicationAccess.CheckClientApplicationsAsync(command.TenantId, inviterId, ct)
        ?? await portalAccounts.CheckGrantAsync(command.TenantId, inviterId, "portal_invitation", ct);

    private static bool CanInvite(User inviter, CreateInvitationCommand command) =>
        inviter.ActorType switch
        {
            UserActorType.PlatformAdmin => command.ActorType == UserActorType.PlatformAdmin
                ? command.TenantId == PlatformTenant.Id
                : command.ActorType == UserActorType.TenantAdmin && command.TenantId != PlatformTenant.Id,

            UserActorType.TenantAdmin => inviter.TenantId == command.TenantId
                && command.TenantId != PlatformTenant.Id
                && command.ActorType
                    is UserActorType.TenantAdmin
                        or UserActorType.TenantEmployee
                        or UserActorType.CustomerPortal,

            // Un empleado con users.invite delegada da de alta compañeros y clientes, nunca otro
            // administrador: delegar el alta de personal es el caso de uso real de ese permiso.
            UserActorType.TenantEmployee => inviter.TenantId == command.TenantId
                && command.TenantId != PlatformTenant.Id
                && command.ActorType is UserActorType.TenantEmployee or UserActorType.CustomerPortal,

            _ => false,
        };
}
