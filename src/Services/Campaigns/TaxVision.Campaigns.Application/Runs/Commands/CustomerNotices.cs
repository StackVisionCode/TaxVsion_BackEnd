using BuildingBlocks.Messaging.CampaignsIntegrationEvents;
using TaxVision.Campaigns.Domain.Campaigns;
using TaxVision.Campaigns.Domain.FreeChannels;
using TaxVision.Campaigns.Domain.Runs;

namespace TaxVision.Campaigns.Application.Runs.Commands;

/// <summary>
/// Push e In-App de un run van a un cliente: Notification resuelve su cuenta de portal, elige el consentimiento por el
/// propósito y colapsa los avisos del mismo run. In-App lleva su caducidad y su botón; el Push abre el aviso In-App
/// del mismo cliente si el run lo lleva y, si no, la portada del portal. El resto de canales sale igual que antes.
/// </summary>
internal sealed class CustomerNotices
{
    /// <summary>Portada autenticada del portal: destino del Push sin aviso In-App.</summary>
    public const string PortalHomePath = "/client/dashboard";

    // Un Push de campaña pasado un día ya no sirve.
    private static readonly TimeSpan PushLifetime = TimeSpan.FromHours(24);

    private readonly Guid _runId;
    private readonly Campaign _campaign;
    private readonly HashSet<string> _customersWithInApp = [];
    private readonly InAppNotice? _inApp;

    public CustomerNotices(Guid runId, Campaign campaign, IEnumerable<CampaignRecipient> pending)
    {
        _runId = runId;
        _campaign = campaign;
        foreach (var recipient in pending)
            if (recipient.Channel == CampaignChannel.InApp)
                _customersWithInApp.Add(recipient.ContactRef);
        var inApp = campaign.InAppNoticeForDelivery();
        _inApp = inApp.IsSuccess ? inApp.Value : null;
    }

    public CampaignDispatchRequestedIntegrationEvent Complete(
        DeviceFreshness freshness,
        CampaignDispatchRequestedIntegrationEvent dispatch
    )
    {
        var now = DateTime.UtcNow;
        var forCustomer = dispatch with
        {
            RecipientKind = "Customer",
            Purpose = _campaign.PurposeForDelivery.ToString(),
            CollapseKey = $"campaign-{dispatch.RunId:N}",
        };
        return dispatch.Channel switch
        {
            nameof(CampaignChannel.Push) => forCustomer with
            {
                ExpiresAtUtc = now.Add(PushLifetime),
                DeviceMaxIdleDays = freshness.Days,
                ActionPath = PushPathFor(dispatch.ContactRef),
            },
            nameof(CampaignChannel.InApp) => forCustomer with
            {
                ExpiresAtUtc = _inApp?.ExpiresAt(now) ?? now.AddDays(InAppNotice.DefaultExpiresAfterDays),
                InAppAction = _inApp?.Action?.ToString(),
            },
            _ => dispatch,
        };
    }

    // Con Push + In-App el Push abre el aviso (mismo id que su SourceEventId en la bandeja).
    private string PushPathFor(string contactRef) =>
        _customersWithInApp.Contains(contactRef) && Guid.TryParse(contactRef, out var customerId)
            ? $"/n/open?ev={CampaignInAppNoticeId.For(_runId, customerId)}"
            : PortalHomePath;
}
