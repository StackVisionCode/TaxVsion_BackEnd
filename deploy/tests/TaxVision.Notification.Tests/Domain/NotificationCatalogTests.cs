using TaxVision.Notification.Domain.Catalog;
using TaxVision.Notification.Domain.Notifications;
using TaxVision.Notification.Domain.Preferences;

namespace TaxVision.Notification.Tests.Domain;

/// <summary>Kinds de las campañas: uno por propósito, con su categoría de preferencia.</summary>
public sealed class NotificationCatalogTests
{
    [Theory]
    [InlineData(NotificationKinds.CampaignOfficeUpdate, NotificationCategory.OfficeUpdates)]
    [InlineData(NotificationKinds.CampaignPromotion, NotificationCategory.Promotions)]
    public void Campaign_kinds_are_registered_with_their_category(string kind, NotificationCategory category)
    {
        var entry = NotificationCatalog.GetRequired(kind);

        Assert.Equal(category, entry.PreferenceCategory);
        Assert.False(entry.IsMandatory);
        Assert.Contains(NotificationChannel.Push, entry.AllowedChannels);
        Assert.Contains(NotificationChannel.InApp, entry.AllowedChannels);
        Assert.Equal(NotificationRecipientPolicy.CustomerPortal, entry.RecipientPolicy);
    }

    [Theory]
    [InlineData(
        NotificationKinds.CampaignOfficeUpdate,
        "Updates from your tax office",
        "Avisos de tu oficina de impuestos"
    )]
    [InlineData(NotificationKinds.CampaignPromotion, "Promotions and offers", "Promociones y ofertas")]
    public void Campaign_kinds_have_their_label_in_english_and_spanish(string kind, string english, string spanish)
    {
        Assert.Equal(english, NotificationCopyCatalog.RenderPush(kind, "en")!.Title);
        Assert.Equal(spanish, NotificationCopyCatalog.RenderPush(kind, "es")!.Title);
    }
}
