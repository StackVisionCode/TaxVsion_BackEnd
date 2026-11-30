using TaxVision.Campaigns.Domain.ChannelControl;

namespace TaxVision.Campaigns.Application.FreeChannels;

/// <summary>
/// Cuota del mes de un canal: lo usado (con lo reservado por runs en curso), el límite, cuándo se reinicia y el estado
/// derivado (<c>ApproachingLimit</c>, <c>LimitReached</c> o null).
/// </summary>
public sealed record FreeChannelQuotaStatus(
    long Used,
    long Limit,
    DateTime? PeriodEndUtc,
    CampaignChannelState? DerivedState
);
