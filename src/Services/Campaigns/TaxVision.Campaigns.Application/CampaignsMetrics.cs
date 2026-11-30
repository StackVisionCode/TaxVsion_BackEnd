using System.Diagnostics.Metrics;

namespace TaxVision.Campaigns.Application;

/// <summary>Métricas de Campaigns. El Meter se llama como el servicio, que OpenTelemetry ya exporta.</summary>
public static class CampaignsMetrics
{
    private static readonly Meter Meter = new("campaigns-service");

    private static readonly Counter<long> ScheduleFireSkipped = Meter.CreateCounter<long>(
        "campaigns_schedule_fire_skipped_total",
        description: "Schedule slots skipped without a run"
    );

    private static readonly Counter<long> DispatchResultUnmatched = Meter.CreateCounter<long>(
        "campaigns_dispatch_result_unmatched_total",
        description: "Dispatch results for a unit that does not exist in its run"
    );

    private static readonly Counter<long> FreeChannelLimitHit = Meter.CreateCounter<long>(
        "campaigns_free_channel_limit_total",
        description: "Push and in-app units or runs a free channel limit excluded, rejected or deferred (or would have)"
    );

    /// <summary>CMP-016/017: un límite de Push o In-App que saltó; <paramref name="mode"/> dice si se aplicó o solo se midió.</summary>
    public static void RecordFreeChannelLimit(string limit, string mode, int count) =>
        FreeChannelLimitHit.Add(
            count,
            new KeyValuePair<string, object?>("limit", limit),
            new KeyValuePair<string, object?>("mode", mode)
        );

    public static void RecordScheduleFireSkipped(string reason) =>
        ScheduleFireSkipped.Add(1, new KeyValuePair<string, object?>("reason", reason));

    public static void RecordDispatchResultUnmatched() => DispatchResultUnmatched.Add(1);
}
