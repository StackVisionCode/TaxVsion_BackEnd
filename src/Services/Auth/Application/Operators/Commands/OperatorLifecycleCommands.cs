using System.Net;
using BuildingBlocks.Common;
using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Platform.OperatorAudit;
using BuildingBlocks.Results;
using BuildingBlocks.Tenancy;
using Microsoft.Extensions.Options;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Application.ApplicationAccess.PortalAccounts;
using TaxVision.Auth.Application.Common;
using TaxVision.Auth.Application.Users.Commands;
using TaxVision.Auth.Domain.Roles;
using TaxVision.Auth.Domain.Users;
using Wolverine;

namespace TaxVision.Auth.Application.Operators.Commands;

public sealed record DeactivateOperatorCommand(Guid TargetUserId, Guid RequestedByUserId, string? Reason);

public sealed record ReactivateOperatorCommand(Guid TargetUserId, Guid RequestedByUserId, string? Reason);

public sealed record ChangeOperatorRolesCommand(
    Guid TargetUserId,
    Guid RequestedByUserId,
    IReadOnlyList<Guid>? RoleIds,
    string? Reason
);

/// <summary>
/// Baja, reactivación y roles de operadores (V2-F1-L11). Reutilizan los casos de uso de usuarios con el tenant de
/// plataforma fijo (sus guardias del Owner incluidas) y añaden motivo y auditoría de operador.
/// </summary>
public static class OperatorLifecycleHandlers
{
    public const string DeactivatedAction = "operator.deactivated";
    public const string ReactivatedAction = "operator.reactivated";
    public const string RolesChangedAction = "operator.roles_changed";

    internal static Result<PlatformOperatorActionRecordedIntegrationEvent?> BuildAudit(
        PlatformAuditOptions options,
        Guid operatorUserId,
        IRequestContext request,
        ICorrelationContext correlation,
        string action,
        Guid targetUserId,
        string reason,
        object? before,
        object? after
    ) =>
        PlatformOperatorAudit.BuildFor(
            options,
            operatorUserId,
            IPAddress.TryParse(request.IpAddress, out var ip) ? ip : null,
            "Auth",
            new PlatformOperatorAction(action, "User", targetUserId.ToString())
            {
                TargetTenantId = PlatformTenant.Id,
                CorrelationId = correlation.CorrelationId,
                Reason = reason,
                Before = before,
                After = after,
            }
        );
}

public static class DeactivateOperatorHandler
{
    public static async Task<Result> Handle(
        DeactivateOperatorCommand command,
        IUserRepository users,
        ITenantAdminLock adminLock,
        SessionAccessCutoff accessCutoff,
        IAuthAuditWriter audit,
        IRequestContext request,
        ICorrelationContext correlation,
        IOptions<PlatformAuditOptions> auditOptions,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        ICredentialTokenRepository credentials,
        PortalAccountLimitGuard portalAccounts,
        IPlatformOwners owners,
        CancellationToken ct
    )
    {
        var reason = PlatformReason.Create(command.Reason);
        if (reason.IsFailure)
            return Result.Failure(reason.Error);

        // Solo se audita un cambio real: desactivar a quien ya está inactivo no deja registro.
        var wasActive = (await users.GetByIdAsync(command.TargetUserId, ct))?.IsActive == true;
        var operatorAudit = OperatorLifecycleHandlers.BuildAudit(
            auditOptions.Value,
            command.RequestedByUserId,
            request,
            correlation,
            OperatorLifecycleHandlers.DeactivatedAction,
            command.TargetUserId,
            reason.Value.Value,
            new { isActive = true },
            new { isActive = false }
        );
        if (operatorAudit.IsFailure)
            return Result.Failure(operatorAudit.Error);

        var deactivated = await DeactivateUserHandler.Handle(
            new DeactivateUserCommand(
                PlatformTenant.Id,
                command.TargetUserId,
                command.RequestedByUserId,
                UserActorType.PlatformAdmin
            ),
            users,
            adminLock,
            accessCutoff,
            audit,
            request,
            correlation,
            unitOfWork,
            bus,
            credentials,
            portalAccounts,
            owners,
            ct
        );
        if (deactivated.IsFailure)
            return deactivated;

        if (wasActive && operatorAudit.Value is { } record)
            await bus.PublishAsync(record);
        return Result.Success();
    }
}

public static class ReactivateOperatorHandler
{
    public static async Task<Result> Handle(
        ReactivateOperatorCommand command,
        IUserRepository users,
        IInvitationRepository invitations,
        ITenantPlanLimitsStore planLimits,
        IAuthAuditWriter audit,
        IRequestContext request,
        ICorrelationContext correlation,
        IOptions<PlatformAuditOptions> auditOptions,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        PortalAccountLimitGuard portalAccounts,
        IPlatformOwners owners,
        CancellationToken ct
    )
    {
        var reason = PlatformReason.Create(command.Reason);
        if (reason.IsFailure)
            return Result.Failure(reason.Error);

        // Solo un Owner actúa sobre otro Owner, también al reactivarlo.
        var manage = await PlatformOwnerGuard.EnsureCanManageAsync(
            PlatformTenant.Id,
            command.RequestedByUserId,
            command.TargetUserId,
            owners,
            ct
        );
        if (manage.IsFailure)
            return manage;

        var wasInactive = (await users.GetByIdAsync(command.TargetUserId, ct))?.IsActive == false;
        var operatorAudit = OperatorLifecycleHandlers.BuildAudit(
            auditOptions.Value,
            command.RequestedByUserId,
            request,
            correlation,
            OperatorLifecycleHandlers.ReactivatedAction,
            command.TargetUserId,
            reason.Value.Value,
            new { isActive = false },
            new { isActive = true }
        );
        if (operatorAudit.IsFailure)
            return Result.Failure(operatorAudit.Error);

        var reactivated = await ReactivateUserHandler.Handle(
            new ReactivateUserCommand(PlatformTenant.Id, command.TargetUserId, command.RequestedByUserId),
            users,
            invitations,
            planLimits,
            audit,
            request,
            correlation,
            unitOfWork,
            bus,
            portalAccounts,
            ct
        );
        if (reactivated.IsFailure)
            return reactivated;

        if (wasInactive && operatorAudit.Value is { } record)
            await bus.PublishAsync(record);
        return Result.Success();
    }
}

public static class ChangeOperatorRolesHandler
{
    public static async Task<Result> Handle(
        ChangeOperatorRolesCommand command,
        IUserRepository users,
        IRoleRepository roles,
        ITenantAdminLock adminLock,
        SessionAccessCutoff accessCutoff,
        IAuthAuditWriter audit,
        IRequestContext request,
        ICorrelationContext correlation,
        IOptions<PlatformAuditOptions> auditOptions,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        IPlatformOwners owners,
        CancellationToken ct
    )
    {
        var reason = PlatformReason.Create(command.Reason);
        if (reason.IsFailure)
            return Result.Failure(reason.Error);

        // Quitar todo acceso es una baja, no un cambio de roles.
        var roleIds = command.RoleIds?.Distinct().ToList() ?? [];
        if (roleIds.Count == 0)
            return Result.Failure(OperatorInvitationHandlers.RoleRequired);

        var before = (await roles.GetUserRolesAsync(command.TargetUserId, ct)).Select(role => role.Id).ToList();

        // Los roles nuevos no pueden dar más de lo que tiene quien asigna. El Owner lo rechaza AssignUserRoles.
        var added = (await roles.GetByIdsAsync(PlatformTenant.Id, roleIds.Except(before).ToList(), ct))
            .Where(role => role.Name != Role.SystemPlatformOwner)
            .ToList();
        var withinCaller = await PlatformGrantCeiling.EnsureWithinCallerAsync(
            command.RequestedByUserId,
            PlatformGrantCeiling.CodesOf(added, await roles.GetPermissionsCatalogAsync(ct)),
            roles,
            owners,
            ct
        );
        if (withinCaller.IsFailure)
            return withinCaller;

        var operatorAudit = OperatorLifecycleHandlers.BuildAudit(
            auditOptions.Value,
            command.RequestedByUserId,
            request,
            correlation,
            OperatorLifecycleHandlers.RolesChangedAction,
            command.TargetUserId,
            reason.Value.Value,
            new { roleIds = before },
            new { roleIds }
        );
        if (operatorAudit.IsFailure)
            return Result.Failure(operatorAudit.Error);

        var changed = await AssignUserRolesHandler.Handle(
            new AssignUserRolesCommand(PlatformTenant.Id, command.TargetUserId, roleIds, command.RequestedByUserId),
            users,
            roles,
            adminLock,
            accessCutoff,
            audit,
            request,
            correlation,
            unitOfWork,
            bus,
            owners,
            ct
        );
        if (changed.IsFailure)
            return changed;

        if (operatorAudit.Value is { } record)
            await bus.PublishAsync(record);
        return Result.Success();
    }
}
