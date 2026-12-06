using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using BuildingBlocks.Messaging.AuthIntegrationEvents;
using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Tenancy;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Application.Common;
using TaxVision.Auth.Domain.Platform;
using TaxVision.Auth.Domain.Users;
using Wolverine;

namespace TaxVision.Auth.Application.Platform.EmergencyGrants;

/// <summary>
/// Activar o terminar una concesión cambia los permisos del solicitante. Sube su <c>PermissionsVersion</c>, guarda y
/// después publica por el outbox: <c>UserRolesChanged</c> con los códigos efectivos ya recalculados, el evento propio
/// (Notification avisa a la oficina), la auditoría y un aviso de seguridad a cada Owner. Lo usan los handlers y el job.
/// </summary>
public static class EmergencyGrantChanges
{
    public static async Task SaveAndPublishAsync(
        EmergencyAccessGrant grant,
        User requester,
        PlatformOperatorActionRecordedIntegrationEvent? record,
        IRoleRepository roles,
        IEmergencyAccessGrantRepository grants,
        IPlatformOwners owners,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        string correlationId,
        CancellationToken ct
    )
    {
        requester.BumpPermissionsVersion();
        await unitOfWork.SaveChangesAsync(ct);

        // Después de guardar: el cálculo ya ve el estado nuevo de la concesión.
        var (roleNames, permissions) = await UserAccessResolver.ResolveAsync(requester, roles, grants, ct);
        var roleIds = (await roles.GetUserRolesAsync(requester.Id, ct))
            .Where(role => role.IsActive)
            .Select(role => role.Id)
            .ToArray();
        var ownerIds = await owners.GetActiveIdsAsync(ct);

        await bus.PublishAsync(
            new UserRolesChangedIntegrationEvent
            {
                TenantId = requester.TenantId,
                UserId = requester.Id,
                PermissionsVersion = requester.PermissionsVersion,
                RoleNames = roleNames.ToArray(),
                RoleIds = roleIds,
                PermissionCodes = permissions.ToArray(),
                ActorType = requester.ActorType.ToString(),
                CorrelationId = correlationId,
            }
        );
        await bus.PublishAsync(Changed(grant, correlationId));
        await AuthOperatorAudit.PublishAsync(bus, record);

        var alertType =
            grant.Status == EmergencyAccessGrantStatus.Active
                ? SecurityAlertType.EmergencyGrantActivated
                : SecurityAlertType.EmergencyGrantEnded;
        var details = JsonSerializer.Serialize(
            new
            {
                grantId = grant.Id,
                officeTenantId = grant.TargetTenantId,
                status = grant.Status.ToString(),
            }
        );
        foreach (var owner in ownerIds.Distinct())
            await bus.PublishAsync(
                new SecurityAlertIntegrationEvent
                {
                    TenantId = PlatformTenant.Id,
                    UserId = owner,
                    AlertType = alertType,
                    DetailsJson = details,
                    CorrelationId = correlationId,
                }
            );
    }

    /// <summary>Mismo id para la misma concesión y estado: un reintento no repite el aviso a la oficina.</summary>
    public static Guid EventIdFor(Guid grantId, EmergencyAccessGrantStatus status)
    {
        var hash = MD5.HashData([.. grantId.ToByteArray(), .. Encoding.UTF8.GetBytes(status.ToString())]);
        hash[6] = (byte)((hash[6] & 0x0F) | 0x30);
        hash[8] = (byte)((hash[8] & 0x3F) | 0x80);
        return new Guid(hash);
    }

    private static EmergencyAccessGrantChangedIntegrationEvent Changed(
        EmergencyAccessGrant grant,
        string correlationId
    ) =>
        new()
        {
            EventId = EventIdFor(grant.Id, grant.Status),
            TenantId = grant.TargetTenantId,
            OccurredOn = grant.EndedAtUtc ?? grant.ActivatedAtUtc ?? DateTime.UtcNow,
            CorrelationId = correlationId,
            GrantId = grant.Id,
            Status = grant.Status.ToString(),
            Capability = grant.Capability.ToString(),
            ActivatedAtUtc = grant.ActivatedAtUtc,
            ExpiresAtUtc = grant.ExpiresAtUtc,
            EndedAtUtc = grant.EndedAtUtc,
        };
}
