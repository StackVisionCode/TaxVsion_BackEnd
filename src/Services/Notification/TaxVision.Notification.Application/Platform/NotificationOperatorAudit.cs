using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Platform.OperatorAudit;
using BuildingBlocks.Results;
using TaxVision.Notification.Application.Abstractions;

namespace TaxVision.Notification.Application.Platform;

/// <summary>
/// Acciones de operador que Notification registra en la auditoría de plataforma. Se arma antes de guardar y se publica
/// después. Nunca lleva valores de credenciales.
/// </summary>
public static class NotificationOperatorAudit
{
    public const string SourceService = "Notification";
    public const string EmailAccountResource = "PlatformEmailAccount";
    public const string EmailAccountConfigured = "notification.email_account_configured";
    public const string EmailAccountTested = "notification.email_account_connection_tested";

    public static Result<PlatformOperatorActionRecordedIntegrationEvent?> Build(
        PlatformOperatorStamp? stamp,
        string action,
        string resourceType,
        string resourceId,
        object? after = null,
        string? reason = null
    ) =>
        PlatformOperatorAudit.BuildFor(
            stamp,
            SourceService,
            new PlatformOperatorAction(action, resourceType, resourceId) { After = after, Reason = reason }
        );

    public static async Task PublishAsync(
        IIntegrationEventPublisher publisher,
        PlatformOperatorActionRecordedIntegrationEvent? record,
        CancellationToken ct
    )
    {
        if (record is not null)
            await publisher.PublishAsync(record, ct);
    }
}
