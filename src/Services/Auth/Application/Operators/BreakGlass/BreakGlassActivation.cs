using BuildingBlocks.Messaging.AuthIntegrationEvents;
using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Application.Common;
using TaxVision.Auth.Domain.Roles;
using TaxVision.Auth.Domain.Users;
using Wolverine;

namespace TaxVision.Auth.Application.Operators.BreakGlass;

/// <summary>
/// Cierre de la activación de emergencia: deja el rol Owner como único rol y publica por el outbox (sale al
/// confirmar) los permisos, el alta o la reactivación, el registro del operador y un aviso a cada operador activo
/// y a la propia cuenta.
/// </summary>
public static class BreakGlassActivation
{
    public static async Task GrantOwnerAndNotifyAsync(
        User account,
        Role ownerRole,
        bool created,
        IRoleRepository roles,
        IBreakGlassAccounts accounts,
        PlatformAuditOptions auditOptions,
        IMessageBus bus,
        string correlationId,
        CancellationToken ct
    )
    {
        await roles.ReplaceUserRolesAsync(account.Id, [ownerRole.Id], null, ct);
        account.BumpPermissionsVersion();
        var catalog = await roles.GetPermissionsCatalogAsync(ct);
        var deniedPermissionIds = await roles.GetDeniedPermissionIdsAsync(account.Id, ct);
        var recipients = (await accounts.GetActiveOperatorIdsAsync(ct)).Append(account.Id);
        var record = BreakGlassNotices.SystemRecord(
            auditOptions,
            account,
            created ? BreakGlassNotices.CreatedAction : BreakGlassNotices.ReactivatedAction,
            BreakGlassNotices.ActivationReason,
            correlationId
        );

        await bus.PublishAsync(
            new UserRolesChangedIntegrationEvent
            {
                TenantId = account.TenantId,
                UserId = account.Id,
                PermissionsVersion = account.PermissionsVersion,
                RoleNames = [ownerRole.Name],
                RoleIds = [ownerRole.Id],
                PermissionCodes = UserAccessResolver.ResolveEffectivePermissionCodes(
                    [ownerRole],
                    catalog,
                    deniedPermissionIds
                ),
                ActorType = account.ActorType.ToString(),
                CorrelationId = correlationId,
            }
        );
        await PublishAccountEventAsync(bus, account, created, correlationId);
        if (record is not null)
            await bus.PublishAsync(record);
        await BreakGlassNotices.AlertAsync(
            bus,
            recipients,
            SecurityAlertType.BreakGlassCreated,
            account.Id,
            correlationId
        );
    }

    // Mismos avisos que el alta por invitación y la reactivación normal: los directorios de los demás servicios.
    private static async Task PublishAccountEventAsync(
        IMessageBus bus,
        User account,
        bool created,
        string correlationId
    )
    {
        if (created)
            await bus.PublishAsync(
                new UserRegisteredIntegrationEvent
                {
                    TenantId = account.TenantId,
                    UserId = account.Id,
                    Email = account.Email,
                    ActorType = account.ActorType.ToString(),
                    Name = account.Name,
                    LastName = account.LastName,
                    CorrelationId = correlationId,
                }
            );
        else
            await bus.PublishAsync(
                new UserReactivatedIntegrationEvent
                {
                    TenantId = account.TenantId,
                    UserId = account.Id,
                    Email = account.Email,
                    ActorType = account.ActorType.ToString(),
                    CorrelationId = correlationId,
                }
            );
    }
}
