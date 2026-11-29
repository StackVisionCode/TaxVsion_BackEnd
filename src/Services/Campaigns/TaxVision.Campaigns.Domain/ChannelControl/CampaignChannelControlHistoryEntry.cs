using TaxVision.Campaigns.Domain.Campaigns;

namespace TaxVision.Campaigns.Domain.ChannelControl;

/// <summary>Una transición del control de canal (auditoría). Sin datos personales; la crea solo el agregado.</summary>
public sealed class CampaignChannelControlHistoryEntry
{
    private CampaignChannelControlHistoryEntry() { }

    public Guid Id { get; private set; }
    public Guid ControlId { get; private set; }
    public Guid TenantId { get; private set; }
    public CampaignChannel Channel { get; private set; }
    public CampaignChannelState FromState { get; private set; }
    public CampaignChannelState ToState { get; private set; }
    public string ReasonCode { get; private set; } = default!;
    public string? ReasonNote { get; private set; }
    public DateTime? BlockedUntilUtc { get; private set; }
    public string SetBy { get; private set; } = default!;
    public DateTime AtUtc { get; private set; }

    /// <summary>Run que disparó la señal automática, si la hubo.</summary>
    public Guid? RunId { get; private set; }

    internal static CampaignChannelControlHistoryEntry Record(
        CampaignChannelControl control,
        CampaignChannelState from,
        ChannelControlReason reason,
        ChannelControlActor actor,
        DateTime atUtc,
        Guid? runId
    ) =>
        new()
        {
            Id = Guid.NewGuid(),
            ControlId = control.Id,
            TenantId = control.TenantId,
            Channel = control.Channel,
            FromState = from,
            ToState = control.State,
            ReasonCode = reason.Code,
            ReasonNote = reason.Note,
            BlockedUntilUtc = control.BlockedUntilUtc,
            SetBy = actor.Value,
            AtUtc = atUtc,
            RunId = runId,
        };
}
