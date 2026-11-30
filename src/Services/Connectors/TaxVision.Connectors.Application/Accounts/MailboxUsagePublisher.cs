using BuildingBlocks.Messaging.SubscriptionIntegrationEvents;
using BuildingBlocks.Quotas;

namespace TaxVision.Connectors.Application.Accounts;

/// <summary>
/// Resumen de uso de buzones para Subscription. Sin período (capacidad): sale en cada cambio, que solo ocurre al
/// conectar o desconectar, así que no hace falta regularlo.
/// </summary>
public static class MailboxUsagePublisher
{
    public static TenantUsageSummaryChangedIntegrationEvent Summary(
        Guid tenantId,
        QuotaUsage usage,
        string correlationId
    ) =>
        new()
        {
            TenantId = tenantId,
            CorrelationId = correlationId,
            Key = MailboxCapacity.Key,
            PeriodKey = UsagePeriod.Ongoing.Key,
            PeriodStartUtc = UsagePeriod.Ongoing.StartUtc,
            PeriodEndUtc = UsagePeriod.Ongoing.EndUtc,
            Used = usage.Used,
            Reserved = usage.Reserved,
            Sequence = usage.Sequence,
            MeasuredAtUtc = usage.UpdatedAtUtc ?? DateTime.UtcNow,
        };
}
