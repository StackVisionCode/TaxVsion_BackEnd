using TaxVision.Campaigns.Domain.Campaigns;
using TaxVision.Campaigns.Domain.ChannelControl;

namespace TaxVision.Campaigns.Application.ChannelControl;

/// <summary>Consulta de plataforma: estado guardado, vigente, último motivo e historial (lo más nuevo primero).</summary>
public sealed record CampaignChannelControlResponse(
    Guid TenantId,
    string Channel,
    string State,
    string EffectiveState,
    string? ReasonCode,
    string? ReasonNote,
    DateTime? BlockedUntilUtc,
    string? SetBy,
    DateTime? SetAtUtc,
    IReadOnlyList<CampaignChannelControlHistoryItem> History
)
{
    public static CampaignChannelControlResponse NeverRestricted(Guid tenantId, CampaignChannel channel) =>
        new(
            tenantId,
            channel.ToString(),
            nameof(CampaignChannelState.Available),
            nameof(CampaignChannelState.Available),
            null,
            null,
            null,
            null,
            null,
            []
        );

    public static CampaignChannelControlResponse From(CampaignChannelControl control, DateTime nowUtc) =>
        new(
            control.TenantId,
            control.Channel.ToString(),
            control.State.ToString(),
            control.EffectiveState(nowUtc).ToString(),
            control.ReasonCode,
            control.ReasonNote,
            control.BlockedUntilUtc,
            control.SetBy,
            control.SetAtUtc,
            control
                .History.OrderByDescending(entry => entry.AtUtc)
                .Select(entry => new CampaignChannelControlHistoryItem(
                    entry.FromState.ToString(),
                    entry.ToState.ToString(),
                    entry.ReasonCode,
                    entry.ReasonNote,
                    entry.BlockedUntilUtc,
                    entry.SetBy,
                    entry.AtUtc,
                    entry.RunId
                ))
                .ToList()
        );
}

/// <summary>Una transición del historial tal como la ve la plataforma.</summary>
public sealed record CampaignChannelControlHistoryItem(
    string FromState,
    string ToState,
    string ReasonCode,
    string? ReasonNote,
    DateTime? BlockedUntilUtc,
    string SetBy,
    DateTime AtUtc,
    Guid? RunId
);
