using BuildingBlocks.Messaging.CampaignsIntegrationEvents;
using TaxVision.Notification.Application.Common;
using TaxVision.Notification.Application.Email.Sending.Campaign;

namespace TaxVision.Notification.Tests;

/// <summary>
/// MAIL-02 (SCR-PE): el correo de campaña lleva baja de un clic (<c>List-Unsubscribe</c> +
/// <c>List-Unsubscribe-Post</c>) y un pie con la oficina, su dirección postal y el enlace de baja. Los valores se
/// escapan. Un pedido viejo sin token sale como antes.
/// </summary>
public sealed class CampaignEmailUnsubscribeTests
{
    private static readonly PortalOptions Portal = new();

    private static CampaignDispatchRequestedIntegrationEvent Dispatch(string? token) =>
        new()
        {
            TenantId = Guid.NewGuid(),
            CorrelationId = "corr",
            CampaignId = Guid.NewGuid(),
            RunId = Guid.NewGuid(),
            RecipientId = Guid.NewGuid(),
            AttemptNo = 1,
            DispatchId = "d-1",
            Channel = "Email",
            ContactRef = "c-1",
            Email = "client@example.com",
            Subject = "Hello",
            Body = "<p>Spring promo</p>",
            UnsubscribeToken = token,
            OfficeName = "Manfer <Tax> Office",
            OfficePostalAddress = "1600 Main St, Miami, FL 33101",
        };

    [Fact]
    public void Footer_has_the_office_address_and_the_unsubscribe_link()
    {
        var footer = CampaignEmailFooter.Build(Dispatch("tok_123"), "acme.taxoffix.io", Portal);

        Assert.Contains("1600 Main St, Miami, FL 33101", footer.Html);
        Assert.Contains("Manfer &lt;Tax&gt; Office", footer.Html);
        Assert.Contains("https://acme.taxoffix.io/unsubscribe?token=tok_123", footer.Html);
        Assert.Contains("https://acme.taxoffix.io/unsubscribe?token=tok_123", footer.Text);
    }

    [Fact]
    public void One_click_header_points_to_the_public_endpoint()
    {
        var footer = CampaignEmailFooter.Build(Dispatch("tok_123"), "acme.taxoffix.io", Portal);

        Assert.Equal("https://acme.taxoffix.io/campaigns/public/unsubscribe/tok_123", footer.ListUnsubscribeUrl);
    }

    [Fact]
    public void A_dispatch_without_a_token_keeps_todays_email()
    {
        var footer = CampaignEmailFooter.Build(Dispatch(null), "acme.taxoffix.io", Portal);

        Assert.Null(footer.ListUnsubscribeUrl);
        Assert.Empty(footer.Html);
    }

    [Fact]
    public void Message_carries_the_header_for_the_provider()
    {
        var message = new CampaignEmailMessage(
            Guid.NewGuid(),
            "client@example.com",
            null,
            "S",
            "<p>H</p>",
            "H",
            Guid.NewGuid(),
            Guid.NewGuid(),
            "d-1",
            ListUnsubscribeUrl: "https://acme.taxoffix.io/campaigns/public/unsubscribe/tok_123"
        );

        Assert.Equal(
            ["<https://acme.taxoffix.io/campaigns/public/unsubscribe/tok_123>", "List-Unsubscribe=One-Click"],
            CampaignEmailHeaders.For(message).Select(h => h.Value)
        );
    }
}
