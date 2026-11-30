namespace TaxVision.Campaigns.Application.ChannelControl;

/// <summary>
/// <c>GET /campaigns/channels/status</c>: estado de Push e In-App para la oficina, su cuota del mes y si los límites
/// se miden (<c>Measure</c>) o se aplican (<c>Enforce</c>).
/// </summary>
public sealed record CampaignChannelStatusResponse(
    IReadOnlyList<CampaignChannelStatusItem> Channels,
    string LimitsMode = "Measure"
);

/// <summary>
/// Un canal: estado vigente y, si es temporal, hasta cuándo. <see cref="Available"/> = interruptor de plataforma
/// encendido. <see cref="ReasonCode"/> = motivo de la restricción vigente (la nota de la plataforma nunca sale).
/// <see cref="Used"/> = destinatarios del mes (con lo reservado por runs en curso), <see cref="Limit"/> = cuota del mes
/// y <see cref="PeriodEndUtc"/> = cuándo se reinicia (PB2, aditivos).
/// </summary>
public sealed record CampaignChannelStatusItem(
    string Channel,
    string State,
    DateTime? BlockedUntilUtc,
    bool Available = true,
    string? ReasonCode = null,
    long? Used = null,
    long? Limit = null,
    DateTime? PeriodEndUtc = null
);
