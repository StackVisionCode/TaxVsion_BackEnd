using BuildingBlocks.Authorization;
using BuildingBlocks.Messaging.CloudStorageIntegrationEvents;
using TaxVision.CloudStorage.Domain.Providers;

namespace TaxVision.CloudStorage.Application.Providers;

/// <summary>Un aviso pendiente de publicar sobre una conexión de External Drive.</summary>
public sealed record CloudConnectionNotice(
    Guid TenantId,
    Guid ConnectionId,
    string Provider,
    string AccountEmail,
    CloudConnectionNoticeKind Kind,
    CloudConnectionState State,
    CloudConnectionStateReason Reason,
    DateTime? GraceEndsAtUtc,
    DateTime OccurredAtUtc
)
{
    public static CloudConnectionNotice For(
        TenantCloudConnection connection,
        CloudConnectionNoticeKind kind,
        CloudConnectionStateReason reason,
        DateTime nowUtc
    ) =>
        new(
            connection.TenantId,
            connection.Id,
            connection.Provider,
            connection.AccountEmail,
            kind,
            connection.State,
            reason,
            connection.GraceEndsAtUtc,
            nowUtc
        );

    public CloudConnectionStateChangedIntegrationEvent ToIntegrationEvent(string? correlationId) =>
        new()
        {
            TenantId = TenantId,
            CorrelationId = correlationId,
            ConnectionId = ConnectionId,
            Provider = Provider,
            AccountEmail = AccountEmail,
            Notice = Kind.ToString(),
            State = State.ToString(),
            Reason = Reason.ToString(),
            GraceEndsAtUtc = GraceEndsAtUtc,
            AudiencePermission = CloudStoragePermissions.SettingsManage,
            ChangedAtUtc = OccurredAtUtc,
        };
}
