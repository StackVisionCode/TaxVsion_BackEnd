using TaxVision.Notification.Domain.Notifications;
using TaxVision.Notification.Domain.Preferences;

namespace TaxVision.Notification.Tests.Domain;

/// <summary>Valor por defecto de cada interruptor cuando el usuario no lo tocó.</summary>
public sealed class NotificationCategoryRulesTests
{
    [Fact]
    public void Office_updates_are_on_by_default_in_push_and_in_app()
    {
        Assert.True(
            NotificationCategoryRules.DefaultEnabled(NotificationCategory.OfficeUpdates, NotificationChannel.Push)
        );
        Assert.True(
            NotificationCategoryRules.DefaultEnabled(NotificationCategory.OfficeUpdates, NotificationChannel.InApp)
        );
    }

    [Fact]
    public void Promotions_push_is_opt_in_and_in_app_stays_on()
    {
        Assert.False(
            NotificationCategoryRules.DefaultEnabled(NotificationCategory.Promotions, NotificationChannel.Push)
        );
        Assert.True(
            NotificationCategoryRules.DefaultEnabled(NotificationCategory.Promotions, NotificationChannel.InApp)
        );
    }

    [Theory]
    [InlineData(NotificationCategory.Collaboration)]
    [InlineData(NotificationCategory.ClientRequests)]
    [InlineData(NotificationCategory.Calendar)]
    public void Existing_categories_keep_their_opt_out_default(NotificationCategory category)
    {
        foreach (var channel in Enum.GetValues<NotificationChannel>())
            Assert.True(NotificationCategoryRules.DefaultEnabled(category, channel));
    }

    [Fact]
    public void New_categories_go_at_the_end_of_the_enum()
    {
        Assert.Equal(7, (int)NotificationCategory.Calendar);
        Assert.Equal(8, (int)NotificationCategory.OfficeUpdates);
        Assert.Equal(9, (int)NotificationCategory.Promotions);
    }

    [Fact]
    public void Only_the_campaign_categories_are_managed_by_the_client()
    {
        var managed = Enum.GetValues<NotificationCategory>().Where(NotificationCategoryRules.IsCustomerManaged);

        Assert.Equal([NotificationCategory.OfficeUpdates, NotificationCategory.Promotions], managed.ToArray());
        Assert.False(NotificationCategoryRules.IsLocked(NotificationCategory.Promotions));
    }
}
