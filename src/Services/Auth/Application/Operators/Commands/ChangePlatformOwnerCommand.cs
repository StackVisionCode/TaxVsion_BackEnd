using System.Net;
using System.Text.Json;
using BuildingBlocks.Common;
using BuildingBlocks.Messaging.AuthIntegrationEvents;
using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Platform.OperatorAudit;
using BuildingBlocks.Results;
using BuildingBlocks.Tenancy;
using Microsoft.Extensions.Options;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Application.Common;
using TaxVision.Auth.Domain.Audit;
using TaxVision.Auth.Domain.Roles;
using TaxVision.Auth.Domain.Users;
using Wolverine;

namespace TaxVision.Auth.Application.Operators.Commands;

/// <summary>Concede (<paramref name="Grant"/>) o retira el rol Platform Owner a un operador, con motivo.</summary>
public sealed record ChangePlatformOwnerCommand(
    Guid TargetUserId,
    Guid RequestedByUserId,
    bool Grant,
    string? Reason,
    string? TicketId
);

/// <summary>
/// Única puerta del rol Owner (DV2-01, DV2-04). Solo un Owner la usa, nunca sobre sí mismo, y nunca deja cero
/// Owners (se cuenta bajo el candado de la oficina). Guarda y luego publica, por el outbox: los permisos nuevos
/// (<c>UserRolesChanged</c>), la auditoría de operador y un aviso de seguridad a cada Owner.
/// </summary>
public static class ChangePlatformOwnerHandler
{
    public const string GrantedAction = "operator.owner.granted";
    public const string RevokedAction = "operator.owner.revoked";

    public static async Task<Result> Handle(
        ChangePlatformOwnerCommand command,
        IUserRepository users,
        IRoleRepository roles,
        IPlatformOwners owners,
        ITenantAdminLock adminLock,
        IAuthAuditWriter audit,
        IRequestContext request,
        ICorrelationContext correlation,
        IOptions<PlatformAuditOptions> auditOptions,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var reason = PlatformReason.Create(command.Reason);
        if (reason.IsFailure)
            return Result.Failure(reason.Error);
        if (command.TargetUserId == command.RequestedByUserId)
            return Result.Failure(PlatformOwnerGuard.SelfAssignment);
        if (!await owners.IsOwnerAsync(command.RequestedByUserId, ct))
            return Result.Failure(PlatformOwnerGuard.OwnerRequired);

        var target = await users.GetByIdAsync(command.TargetUserId, ct);
        if (target is null || target.TenantId != PlatformTenant.Id || target.ActorType != UserActorType.PlatformAdmin)
            return Result.Failure(new Error("User.NotFound", "Operator does not exist."));
        if (command.Grant && !target.IsActive)
            return Result.Failure(new Error("User.Inactive", "Only an active operator can become an owner."));

        var ownerRole = await roles.GetSystemRoleAsync(PlatformTenant.Id, Role.SystemPlatformOwner, ct);
        if (ownerRole is null)
            return Result.Failure(new Error("Role.NotFound", "The Platform Owner role does not exist."));

        var currentRoles = await roles.GetUserRolesAsync(target.Id, ct);
        var wasOwner = currentRoles.Any(role => role.Id == ownerRole.Id);
        if (wasOwner == command.Grant)
            return Result.Success();

        if (!command.Grant)
        {
            await adminLock.AcquireAsync(PlatformTenant.Id, ct);
            var remains = PlatformOwnerGuard.EnsureAnotherOwnerRemains(await owners.CountActiveAsync(ct));
            if (remains.IsFailure)
                return remains;
        }

        var operatorAudit = PlatformOperatorAudit.BuildFor(
            auditOptions.Value,
            command.RequestedByUserId,
            IPAddress.TryParse(request.IpAddress, out var ip) ? ip : null,
            "Auth",
            new PlatformOperatorAction(command.Grant ? GrantedAction : RevokedAction, "User", target.Id.ToString())
            {
                Reason = reason.Value.Value,
                TicketId = command.TicketId,
                Before = new { owner = wasOwner },
                CorrelationId = correlation.CorrelationId,
                After = new { owner = command.Grant },
            }
        );
        if (operatorAudit.IsFailure)
            return Result.Failure(operatorAudit.Error);

        List<Role> newRoles = command.Grant
            ? [.. currentRoles, ownerRole]
            : currentRoles.Where(role => role.Id != ownerRole.Id).ToList();
        // Aviso a los Owners de antes y al operador afectado.
        var alertRecipients = (await owners.GetActiveIdsAsync(ct)).Append(target.Id).Distinct().ToList();

        await roles.ReplaceUserRolesAsync(
            target.Id,
            newRoles.Select(role => role.Id).ToList(),
            command.RequestedByUserId,
            ct
        );
        target.BumpPermissionsVersion();
        var catalog = await roles.GetPermissionsCatalogAsync(ct);
        var deniedPermissionIds = await roles.GetDeniedPermissionIdsAsync(target.Id, ct);

        await audit.AddAsync(
            AuthAuditLog.Record(
                PlatformTenant.Id,
                command.RequestedByUserId,
                AuthAuditAction.UserRolesChanged,
                true,
                request.IpAddress,
                request.UserAgent,
                correlation.CorrelationId,
                targetType: "User",
                targetId: target.Id,
                detailsJson: JsonSerializer.Serialize(
                    new { roles = newRoles.Select(role => role.Name), owner = command.Grant }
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
                RoleNames = newRoles.Select(role => role.Name).ToArray(),
                RoleIds = newRoles.Select(role => role.Id).ToArray(),
                PermissionCodes = UserAccessResolver.ResolveEffectivePermissionCodes(
                    newRoles,
                    catalog,
                    deniedPermissionIds
                ),
                ActorType = target.ActorType.ToString(),
                CorrelationId = correlation.CorrelationId,
            }
        );
        if (operatorAudit.Value is { } record)
            await bus.PublishAsync(record);
        foreach (var recipient in alertRecipients)
            await bus.PublishAsync(
                new SecurityAlertIntegrationEvent
                {
                    TenantId = PlatformTenant.Id,
                    UserId = recipient,
                    AlertType = SecurityAlertType.PlatformOwnerChanged,
                    IpAddress = request.IpAddress,
                    UserAgent = request.UserAgent,
                    DetailsJson = JsonSerializer.Serialize(new { targetUserId = target.Id, owner = command.Grant }),
                    CorrelationId = correlation.CorrelationId,
                }
            );
        return Result.Success();
    }
}
