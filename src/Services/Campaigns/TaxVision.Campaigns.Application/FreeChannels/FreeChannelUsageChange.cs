using BuildingBlocks.Quotas;
using TaxVision.Campaigns.Domain.Campaigns;

namespace TaxVision.Campaigns.Application.FreeChannels;

/// <summary>Un cambio del contador de un canal: el uso después del cambio, lo consumido antes, el límite y el período.</summary>
public sealed record FreeChannelUsageChange(
    CampaignChannel Channel,
    string Key,
    QuotaUsage Usage,
    long ConsumedBefore,
    long Limit,
    UsagePeriod Period
);
