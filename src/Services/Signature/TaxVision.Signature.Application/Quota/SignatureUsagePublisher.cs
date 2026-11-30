using System.Collections.Concurrent;
using BuildingBlocks.Messaging.SubscriptionIntegrationEvents;
using BuildingBlocks.Quotas;

namespace TaxVision.Signature.Application.Quota;

/// <summary>
/// Resumen de uso de <c>signature.requests_per_period</c> para Subscription, regulado: como mucho uno cada 5 minutos
/// por oficina, salvo al cruzar el 80 % o el 100 % o al cambiar de período. Lo que no sale enseguida queda en una puesta
/// al día programada (una por oficina). En memoria de la instancia: con varias réplicas puede salir uno por réplica, y
/// Subscription descarta lo repetido por secuencia.
/// </summary>
public sealed class SignatureUsagePublisher(TimeProvider clock)
{
    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(5);

    private readonly ConcurrentDictionary<Guid, Slot> _slots = new();

    /// <summary>Mensajes regulados tras un cambio del contador (<paramref name="consumedBefore"/> = antes del cambio).</summary>
    public SignatureQuotaMessages For(
        Guid tenantId,
        QuotaUsage usage,
        long consumedBefore,
        long? limit,
        UsagePeriod period,
        string correlationId
    )
    {
        var crossed = CrossedThreshold(consumedBefore, usage.Consumed, limit);
        if (TryPublishNow(tenantId, period.Key, crossed))
            return new([Summary(tenantId, usage, period.Key, period.StartUtc, period.EndUtc, correlationId)], []);

        if (ScheduleCatchUp(tenantId) is not { } at)
            return SignatureQuotaMessages.Empty;
        var catchUp = new PublishSignatureUsageSummaryCommand(tenantId, period.Key, period.StartUtc, period.EndUtc);
        return new([], [new ScheduledSignatureQuotaMessage(catchUp, new DateTimeOffset(at, TimeSpan.Zero))]);
    }

    /// <summary>Sin regular (puesta al día y republicación diaria): lo marca como publicado.</summary>
    public TenantUsageSummaryChangedIntegrationEvent Published(
        Guid tenantId,
        QuotaUsage usage,
        string periodKey,
        DateTime periodStartUtc,
        DateTime? periodEndUtc,
        string correlationId
    )
    {
        var slot = _slots.GetOrAdd(tenantId, _ => new Slot());
        lock (slot)
        {
            slot.PeriodKey = periodKey;
            slot.PublishedAtUtc = Now;
            slot.CatchUpAtUtc = null;
        }
        return Summary(tenantId, usage, periodKey, periodStartUtc, periodEndUtc, correlationId);
    }

    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    private bool TryPublishNow(Guid tenantId, string periodKey, bool crossedThreshold)
    {
        var slot = _slots.GetOrAdd(tenantId, _ => new Slot());
        lock (slot)
        {
            var throttled = slot.PeriodKey == periodKey && Now - slot.PublishedAtUtc < Interval;
            if (throttled && !crossedThreshold)
                return false;
            slot.PeriodKey = periodKey;
            slot.PublishedAtUtc = Now;
            return true;
        }
    }

    // Una sola puesta al día pendiente por oficina.
    private DateTime? ScheduleCatchUp(Guid tenantId)
    {
        var slot = _slots.GetOrAdd(tenantId, _ => new Slot());
        lock (slot)
        {
            if (slot.CatchUpAtUtc is not null)
                return null;
            slot.CatchUpAtUtc = slot.PublishedAtUtc + Interval;
            return slot.CatchUpAtUtc;
        }
    }

    private static bool CrossedThreshold(long before, long after, long? limit)
    {
        if (limit is not { } max || max <= 0)
            return false;
        return Crosses(before, after, max, 80) || Crosses(before, after, max, 100);
    }

    private static bool Crosses(long before, long after, long limit, int percent) =>
        before * 100 < limit * percent && after * 100 >= limit * percent;

    private TenantUsageSummaryChangedIntegrationEvent Summary(
        Guid tenantId,
        QuotaUsage usage,
        string periodKey,
        DateTime periodStartUtc,
        DateTime? periodEndUtc,
        string correlationId
    ) =>
        new()
        {
            TenantId = tenantId,
            CorrelationId = correlationId,
            Key = SignatureRequestQuota.Key,
            PeriodKey = periodKey,
            PeriodStartUtc = periodStartUtc,
            PeriodEndUtc = periodEndUtc,
            Used = usage.Used,
            Reserved = usage.Reserved,
            Sequence = usage.Sequence,
            MeasuredAtUtc = usage.UpdatedAtUtc ?? Now,
        };

    private sealed class Slot
    {
        public string? PeriodKey { get; set; }
        public DateTime PublishedAtUtc { get; set; }
        public DateTime? CatchUpAtUtc { get; set; }
    }
}
