using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Platform.OperatorAudit;
using BuildingBlocks.Results;
using Wolverine;

namespace TaxVision.Connectors.Application.Platform;

/// <summary>
/// V2-F2-L07: acciones de operador que Connectors registra en la auditoría de plataforma. Solo con el sello del comando
/// (lo pone la Api para un PlatformAdmin con la auditoría encendida). Se arma antes de guardar y se publica después.
/// </summary>
public static class ConnectorsOperatorAudit
{
    public const string SourceService = "Connectors";
    public const string MailboxQuotaPolicyResource = "MailboxQuotaPolicy";
    public const string MailboxQuotaPolicyChanged = "connectors.mailbox_quota_policy_changed";

    public static Result<PlatformOperatorActionRecordedIntegrationEvent?> Build(
        PlatformOperatorStamp? stamp,
        string action,
        string resourceType,
        string resourceId,
        object? before = null,
        object? after = null,
        string? reason = null
    ) =>
        PlatformOperatorAudit.BuildFor(
            stamp,
            SourceService,
            new PlatformOperatorAction(action, resourceType, resourceId)
            {
                Before = before,
                After = after,
                Reason = ReasonOf(reason),
            }
        );

    /// <summary>Solo viaja el motivo que cumple <see cref="PlatformReason"/>; el completo queda en el historial propio.</summary>
    public static string? ReasonOf(string? reason) =>
        PlatformReason.Create(reason) is { IsSuccess: true } parsed ? parsed.Value.Value : null;

    public static async Task PublishAsync(IMessageBus bus, PlatformOperatorActionRecordedIntegrationEvent? record)
    {
        if (record is not null)
            await bus.PublishAsync(record);
    }
}
