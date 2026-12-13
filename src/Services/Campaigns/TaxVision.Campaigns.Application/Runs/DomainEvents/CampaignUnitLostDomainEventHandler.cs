using TaxVision.Campaigns.Application.Runs.Commands;
using TaxVision.Campaigns.Domain.Runs.Events;

namespace TaxVision.Campaigns.Application.Runs.DomainEvents;

/// <summary>Un mensaje cobrado no se entregó: pide su devolución al Wallet. Push e In-App no se cobran.</summary>
public static class CampaignUnitLostDomainEventHandler
{
    public static RefundCampaignUnitCommand? Handle(CampaignUnitLostDomainEvent lost) =>
        BillableChannels.IsBillable(lost.Channel)
            ? new RefundCampaignUnitCommand(lost.TenantId, lost.RunId, lost.RecipientId, lost.LostAtUtc)
            : null;
}
