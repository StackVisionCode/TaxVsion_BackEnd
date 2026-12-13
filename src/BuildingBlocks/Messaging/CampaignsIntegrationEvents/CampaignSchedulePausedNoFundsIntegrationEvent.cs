using Wolverine.Attributes;

namespace BuildingBlocks.Messaging.CampaignsIntegrationEvents;

/// <summary>
/// Una campaña agendada no salió por falta de saldo y quedó en pausa. Sale sola si la oficina recarga antes de
/// <see cref="ResumesUntilUtc"/>. Notification avisa a quien maneja el Wallet.
/// </summary>
[MessageIdentity("campaign.schedule_paused_no_funds.v1")]
public sealed record CampaignSchedulePausedNoFundsIntegrationEvent : IntegrationEvent
{
    public required Guid ScheduleId { get; init; }
    public required Guid CampaignId { get; init; }
    public required string CampaignName { get; init; }
    public required long DeficitMicros { get; init; }
    public required string Currency { get; init; }
    public required DateTime ResumesUntilUtc { get; init; }
}
