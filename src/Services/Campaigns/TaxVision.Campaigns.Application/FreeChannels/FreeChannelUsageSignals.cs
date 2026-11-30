using System.Security.Cryptography;
using System.Text;
using BuildingBlocks.Messaging.CampaignsIntegrationEvents;
using BuildingBlocks.Messaging.SubscriptionIntegrationEvents;
using BuildingBlocks.Quotas;
using TaxVision.Campaigns.Application.FreeChannels.Commands;
using TaxVision.Campaigns.Domain.FreeChannels;

namespace TaxVision.Campaigns.Application.FreeChannels;

/// <summary>
/// Qué sale de un cambio de la cuota: el resumen de uso para Subscription (regulado) y, con los límites aplicados, el
/// aviso a los administradores al cruzar el 80 % o el 100 %.
/// </summary>
public static class FreeChannelUsageSignals
{
    // Namespace fijo del id del aviso: cambiarlo repetiría avisos ya enviados.
    private static readonly Guid NoticeNamespace = new("6d0f2c5b-81a4-4e37-9b2e-5f1c8a3d7e90");

    public static FreeChannelQuotaMessages For(
        Guid tenantId,
        IReadOnlyList<FreeChannelUsageChange> changes,
        bool notify,
        FreeChannelUsageThrottle throttle,
        string correlationId
    )
    {
        var now = new List<object>();
        var later = new List<ScheduledFreeChannelMessage>();
        foreach (var change in changes)
        {
            var crossed = FreeChannelQuotaThreshold.Crossed(change.ConsumedBefore, change.Usage.Consumed, change.Limit);
            if (throttle.TryPublishNow(tenantId, change.Key, change.Period.Key, crossed is not null))
                now.Add(
                    Summary(
                        tenantId,
                        change.Key,
                        change.Period.Key,
                        change.Period.StartUtc,
                        change.Period.EndUtc,
                        change.Usage,
                        correlationId
                    )
                );
            else if (throttle.ScheduleCatchUp(tenantId, change.Key) is { } at)
                later.Add(
                    new ScheduledFreeChannelMessage(CatchUp(tenantId, change), new DateTimeOffset(at, TimeSpan.Zero))
                );

            if (notify && crossed is { } threshold)
                now.Add(Notice(tenantId, change, threshold, correlationId));
        }

        return new FreeChannelQuotaMessages(now, later);
    }

    public static TenantUsageSummaryChangedIntegrationEvent Summary(
        Guid tenantId,
        string key,
        string periodKey,
        DateTime periodStartUtc,
        DateTime? periodEndUtc,
        QuotaUsage usage,
        string correlationId
    ) =>
        new()
        {
            TenantId = tenantId,
            CorrelationId = correlationId,
            Key = key,
            PeriodKey = periodKey,
            PeriodStartUtc = periodStartUtc,
            PeriodEndUtc = periodEndUtc,
            Used = usage.Used,
            Reserved = usage.Reserved,
            Sequence = usage.Sequence,
            MeasuredAtUtc = usage.UpdatedAtUtc ?? DateTime.UtcNow,
        };

    private static PublishFreeChannelUsageSummaryCommand CatchUp(Guid tenantId, FreeChannelUsageChange change) =>
        new(tenantId, change.Key, change.Period.Key, change.Period.StartUtc, change.Period.EndUtc);

    private static CampaignChannelQuotaThresholdReachedIntegrationEvent Notice(
        Guid tenantId,
        FreeChannelUsageChange change,
        int threshold,
        string correlationId
    ) =>
        new()
        {
            EventId = NoticeId(tenantId, change.Key, change.Period.Key, threshold),
            TenantId = tenantId,
            CorrelationId = correlationId,
            Channel = change.Channel.ToString(),
            Key = change.Key,
            ThresholdPercent = threshold,
            Limit = change.Limit,
            Consumed = change.Usage.Consumed,
            PeriodKey = change.Period.Key,
            PeriodEndUtc = change.Period.EndUtc,
        };

    // UUID v5 de oficina|clave|período|umbral: un aviso por umbral y período aunque se repita el cruce.
    private static Guid NoticeId(Guid tenantId, string key, string periodKey, int threshold)
    {
        var name = Encoding.UTF8.GetBytes($"{tenantId:D}|{key}|{periodKey}|{threshold}");
        var input = new byte[16 + name.Length];
        NoticeNamespace.TryWriteBytes(input, bigEndian: true, out _);
        name.CopyTo(input, 16);

        var hash = SHA1.HashData(input);
        hash[6] = (byte)((hash[6] & 0x0F) | 0x50);
        hash[8] = (byte)((hash[8] & 0x3F) | 0x80);
        return new Guid(hash.AsSpan(0, 16), bigEndian: true);
    }
}
