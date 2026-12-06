using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Platform.OperatorAudit;
using BuildingBlocks.Results;
using Wolverine;

namespace TaxVision.Sms.Application.Platform;

/// <summary>Cambios de operador que Sms registra en la auditoría de plataforma. Solo con el sello del comando.</summary>
public static class SmsOperatorAudit
{
    public const string SourceService = "Sms";

    // Tarifas por segmento (sin oficina).
    public const string RatesChanged = "sms.rates_changed";
    public const string RatesResource = "SmsRates";
    public const string RatesResourceId = "sms-rates";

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
                Reason = reason,
            }
        );

    public static async Task PublishAsync(IMessageBus bus, PlatformOperatorActionRecordedIntegrationEvent? record)
    {
        if (record is not null)
            await bus.PublishAsync(record);
    }
}
