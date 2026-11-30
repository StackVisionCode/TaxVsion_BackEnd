using TaxVision.Campaigns.Domain.Campaigns;
using TaxVision.Campaigns.Domain.Runs;

namespace TaxVision.Campaigns.Application.Runs;

/// <summary>
/// Informe de un canal del run (<c>04</c> §3.9): unidades por estado, desglose por estado y motivo y, en Push, los
/// dispositivos intentados y aceptados por el servicio de push (nunca «entregados»). <see cref="Pending"/> = aún sin
/// resultado (pendientes o en vuelo).
/// </summary>
public sealed record CampaignRunChannelReport(
    string Channel,
    int Total,
    int Pending,
    int Accepted,
    int Delivered,
    int Failed,
    int Skipped,
    int Unknown,
    IReadOnlyList<CampaignRunReasonCount> Reasons,
    int? DevicesAttempted,
    int? DevicesAccepted
)
{
    public static IReadOnlyList<CampaignRunChannelReport> For(IEnumerable<CampaignRecipient> recipients) =>
        recipients.GroupBy(r => r.Channel).OrderBy(g => g.Key).Select(g => Of(g.Key, g.ToList())).ToList();

    private static CampaignRunChannelReport Of(CampaignChannel channel, IReadOnlyList<CampaignRecipient> units)
    {
        var isPush = channel == CampaignChannel.Push;
        return new CampaignRunChannelReport(
            channel.ToString(),
            units.Count,
            units.Count(u => u.State is DispatchState.Pending or DispatchState.Dispatched),
            units.Count(u => u.State == DispatchState.Accepted),
            units.Count(u => u.State == DispatchState.Delivered),
            units.Count(u => u.State == DispatchState.Failed),
            units.Count(u => u.State == DispatchState.Skipped),
            units.Count(u => u.State == DispatchState.Unknown),
            ReasonsOf(units),
            isPush ? units.Sum(u => u.DevicesAttempted ?? 0) : null,
            isPush ? units.Sum(u => u.DevicesAccepted ?? 0) : null
        );
    }

    private static IReadOnlyList<CampaignRunReasonCount> ReasonsOf(IReadOnlyList<CampaignRecipient> units) =>
        units
            .Where(u =>
                u.Reason is not null
                && u.State is DispatchState.Failed or DispatchState.Skipped or DispatchState.Unknown
            )
            .GroupBy(u => (State: u.State.ToString(), Reason: u.Reason!))
            .OrderBy(g => g.Key.State, StringComparer.Ordinal)
            .ThenBy(g => g.Key.Reason, StringComparer.Ordinal)
            .Select(g => new CampaignRunReasonCount(g.Key.State, g.Key.Reason, g.Count()))
            .ToList();
}
