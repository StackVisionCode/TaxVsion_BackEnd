using Wolverine.Attributes;

namespace BuildingBlocks.Messaging.CampaignsIntegrationEvents;

/// <summary>
/// <c>campaigns.channel_quota_threshold_reached.v1</c> — la oficina cruzó el 80 % o el 100 % de su cuota gratuita del
/// mes en Push o In-App (CMP-013). Notification avisa a los administradores de la oficina. Sale una vez por umbral y
/// período (el <c>EventId</c> es determinista) y solo con los límites aplicados. Sin datos personales.
/// </summary>
[MessageIdentity("campaigns.channel_quota_threshold_reached.v1")]
public sealed record CampaignChannelQuotaThresholdReachedIntegrationEvent : IntegrationEvent
{
    /// <summary><c>Push</c> o <c>InApp</c>.</summary>
    public required string Channel { get; init; }

    /// <summary>Clave de derechos de la cuota (<c>campaigns.push_recipients_per_period</c>…).</summary>
    public required string Key { get; init; }

    /// <summary>80 o 100.</summary>
    public required int ThresholdPercent { get; init; }

    public required long Limit { get; init; }

    /// <summary>Usado más reservado por runs en curso.</summary>
    public required long Consumed { get; init; }

    /// <summary>Fecha de inicio del período (<c>yyyy-MM-dd</c>).</summary>
    public required string PeriodKey { get; init; }

    /// <summary>Cuándo se reinicia la cuota.</summary>
    public DateTime? PeriodEndUtc { get; init; }
}
