using Wolverine.Attributes;

namespace BuildingBlocks.Messaging.CampaignsIntegrationEvents;

/// <summary>
/// Una campaña programada venció mientras la oficina no podía enviar campañas (suspendida o sin el módulo). Quedó en
/// pausa: solo sale si la oficina la reanuda. Notification avisa a quien maneja campañas.
/// </summary>
[MessageIdentity("campaign.schedule_missed.v1")]
public sealed record CampaignScheduleMissedIntegrationEvent : IntegrationEvent
{
    public required Guid ScheduleId { get; init; }
    public required Guid CampaignId { get; init; }
    public required string CampaignName { get; init; }
    public required DateTime DueAtUtc { get; init; }
}
