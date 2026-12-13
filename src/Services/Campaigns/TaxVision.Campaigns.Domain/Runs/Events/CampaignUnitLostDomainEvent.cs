using BuildingBlocks.Domain;
using TaxVision.Campaigns.Domain.Campaigns;

namespace TaxVision.Campaigns.Domain.Runs.Events;

/// <summary>Un mensaje se dio por perdido después de cerrar el run (ya cobrado): toca devolverlo al saldo.</summary>
public sealed record CampaignUnitLostDomainEvent(
    Guid RunId,
    Guid TenantId,
    Guid RecipientId,
    CampaignChannel Channel,
    DateTime LostAtUtc
) : IDomainEvent;
