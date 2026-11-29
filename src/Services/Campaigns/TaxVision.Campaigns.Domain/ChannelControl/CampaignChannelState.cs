namespace TaxVision.Campaigns.Domain.ChannelControl;

/// <summary>
/// CMP-019: estado del canal Push o In-App de una oficina. <see cref="ApproachingLimit"/> y <see cref="LimitReached"/>
/// se derivan de la cuota (PB2) y no se guardan; los tres últimos sí.
/// </summary>
public enum CampaignChannelState
{
    Available = 0,
    ApproachingLimit = 1,
    LimitReached = 2,
    TemporarilyThrottled = 3,
    SuspendedForAbuse = 4,
    AdministrativelyDisabled = 5,
}
