using System.Text.Json;
using BuildingBlocks.Common;
using BuildingBlocks.Messaging.AuthIntegrationEvents;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Domain.Audit;
using TaxVision.Auth.Domain.Ownership;
using Wolverine;

namespace TaxVision.Auth.Application.Ownership;

/// <summary>Acciones de la transferencia de dueño en la auditoría de la oficina.</summary>
public static class OwnershipAudit
{
    public const string TargetType = "OwnershipTransfer";

    public const string TransferStarted = "auth.ownership.transfer_started";
    public const string TransferAccepted = "auth.ownership.transfer_accepted";
    public const string TransferDeclined = "auth.ownership.transfer_declined";
    public const string TransferCancelled = "auth.ownership.transfer_cancelled";
    public const string TransferExpired = "auth.ownership.transfer_expired";
    public const string TransferReverted = "auth.ownership.transfer_reverted";

    public static Task RecordAsync(
        IAuthAuditWriter audit,
        IRequestContext? request,
        string? correlationId,
        OwnershipTransfer transfer,
        Guid? actorUserId,
        string action,
        CancellationToken ct
    ) =>
        audit.AddAsync(
            AuthAuditLog.Record(
                transfer.TenantId,
                actorUserId,
                action,
                true,
                request?.IpAddress,
                request?.UserAgent,
                correlationId,
                targetType: TargetType,
                targetId: transfer.Id,
                detailsJson: JsonSerializer.Serialize(
                    new
                    {
                        fromUserId = transfer.FromUserId,
                        toUserId = transfer.ToUserId,
                        status = transfer.Status.ToString(),
                        expiresAtUtc = transfer.ExpiresAtUtc,
                        revertibleUntilUtc = transfer.RevertibleUntilUtc,
                    }
                ),
                actorType: request?.ActorType
            ),
            ct
        );

    /// <summary>Aviso por correo y en la app; quien hizo la acción no recibe el aviso de la oficina.</summary>
    public static ValueTask AlertAsync(
        IMessageBus bus,
        Guid tenantId,
        Guid userId,
        string alertType,
        Guid? actorUserId,
        IRequestContext request,
        ICorrelationContext correlation
    ) =>
        bus.PublishAsync(
            new SecurityAlertIntegrationEvent
            {
                TenantId = tenantId,
                UserId = userId,
                AlertType = alertType,
                IpAddress = request.IpAddress,
                UserAgent = request.UserAgent,
                CorrelationId = correlation.CorrelationId,
                DetailsJson = JsonSerializer.Serialize(new { actorUserId }),
            }
        );
}

/// <summary>Acciones del soporte de identidad: en la auditoría de plataforma y en la de la oficina afectada.</summary>
public static class IdentitySupportAudit
{
    public const string Resource = "IdentitySupportRequest";

    // Auditoría de plataforma (operador).
    public const string MfaResetRequested = "identity_support.mfa_reset_requested";
    public const string MfaResetApplied = "identity_support.mfa_reset_applied";
    public const string OwnerChangeRequested = "identity_support.owner_change_requested";
    public const string OwnerChangeApplied = "identity_support.owner_change_applied";
    public const string RequestCancelled = "identity_support.request_cancelled";
    public const string PolicyUpdated = "identity_support.policy_updated";

    // Auditoría de la oficina (o de la plataforma si el afectado es un operador).
    public const string OfficeMfaResetRequested = "auth.support.mfa_reset_requested";
    public const string OfficeMfaResetApplied = "auth.support.mfa_reset_applied";
    public const string OfficeOwnerChangeRequested = "auth.support.owner_change_requested";
    public const string OfficeOwnerChangeApplied = "auth.support.owner_change_applied";
    public const string OfficeOwnerChangeRejected = "auth.support.owner_change_rejected";
    public const string OfficeRequestCancelled = "auth.support.request_cancelled";

    /// <summary>Motivo de revocación de sesiones tras el reset; lo lee el CRM en el aviso de cierre.</summary>
    public const string MfaResetBySupportReason = "mfa_reset_by_support";

    public static object Snapshot(IdentitySupportRequest request) =>
        new
        {
            kind = request.Kind.ToString(),
            status = request.Status.ToString(),
            targetUserId = request.TargetUserId,
            newOwnerUserId = request.NewOwnerUserId,
            requestedByUserId = request.RequestedByUserId,
            eligibleAtUtc = request.EligibleAtUtc,
            closedByUserId = request.ClosedByUserId,
        };

    public static Task RecordOfficeAsync(
        IAuthAuditWriter audit,
        IRequestContext request,
        string? correlationId,
        IdentitySupportRequest supportRequest,
        Guid actorUserId,
        string action,
        CancellationToken ct
    ) =>
        audit.AddAsync(
            AuthAuditLog.Record(
                supportRequest.TargetTenantId,
                actorUserId,
                action,
                true,
                request.IpAddress,
                request.UserAgent,
                correlationId,
                targetType: "User",
                targetId: supportRequest.TargetUserId,
                detailsJson: JsonSerializer.Serialize(
                    new
                    {
                        requestId = supportRequest.Id,
                        kind = supportRequest.Kind.ToString(),
                        status = supportRequest.Status.ToString(),
                        ticket = supportRequest.TicketNumber,
                        newOwnerUserId = supportRequest.NewOwnerUserId,
                        eligibleAtUtc = supportRequest.EligibleAtUtc,
                    }
                ),
                actorType: request.ActorType
            ),
            ct
        );
}
