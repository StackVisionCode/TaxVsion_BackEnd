using BuildingBlocks.Common;
using BuildingBlocks.Quotas;
using Wolverine;

namespace TaxVision.Campaigns.Application.FreeChannels.Commands;

/// <summary>Puesta al día del resumen de uso regulado: publica el contador tal como está al vencer los 5 minutos.</summary>
public sealed record PublishFreeChannelUsageSummaryCommand(
    Guid TenantId,
    string Key,
    string PeriodKey,
    DateTime PeriodStartUtc,
    DateTime? PeriodEndUtc
);

public static class PublishFreeChannelUsageSummaryHandler
{
    public static async Task Handle(
        PublishFreeChannelUsageSummaryCommand command,
        IQuotaLedger ledger,
        FreeChannelUsageThrottle throttle,
        ICorrelationContext correlation,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var usage = await ledger.GetUsageAsync(command.TenantId, command.Key, command.PeriodKey, ct);
        throttle.MarkPublished(command.TenantId, command.Key, command.PeriodKey);
        await bus.PublishAsync(
            FreeChannelUsageSignals.Summary(
                command.TenantId,
                command.Key,
                command.PeriodKey,
                command.PeriodStartUtc,
                command.PeriodEndUtc,
                usage,
                correlation.CorrelationId
            )
        );
    }
}
