using TaxVision.Notification.Domain.Catalog;
using TaxVision.Notification.Domain.Notifications;
using TaxVision.Notification.Domain.Preferences;

namespace TaxVision.Notification.Tests;

/// <summary>CA-24: qué avisos no se pueden apagar, para explicarlos en Settings → Notifications.</summary>
public sealed class MandatoryNoticesTests
{
    [Theory]
    [InlineData(NotificationKinds.CloudStorageFileInfected, NotificationCategory.StorageAndQuota)]
    [InlineData(NotificationKinds.WalletFrozen, NotificationCategory.Billing)]
    [InlineData(NotificationKinds.SubscriptionStatusChanged, NotificationCategory.Billing)]
    [InlineData(NotificationKinds.AuthSecurityAlert, NotificationCategory.AccountSecurity)]
    [InlineData(NotificationKinds.CommunicationSupportReassigned, NotificationCategory.Collaboration)]
    public void The_office_list_includes_what_its_people_cannot_turn_off(string kind, NotificationCategory category)
    {
        var notice = Assert.Single(NotificationCatalog.MandatoryForStaff, notice => notice.Kind == kind);
        Assert.Equal(category, notice.Category);
        Assert.Contains(NotificationChannel.InApp, notice.Channels);
    }

    [Fact]
    public void Push_is_left_out_when_the_notice_can_be_muted_there() =>
        Assert.Equal(
            [NotificationChannel.Email, NotificationChannel.InApp],
            NotificationCatalog
                .MandatoryForStaff.Single(notice => notice.Kind == NotificationKinds.CloudStorageFileInfected)
                .Channels.Order()
        );

    [Theory]
    [InlineData(NotificationKinds.WalletLowBalance)] // se puede apagar
    [InlineData(NotificationKinds.TasksClientRequestCreated)] // va al cliente
    [InlineData(NotificationKinds.TasksFormAccessCode)] // va a un externo
    [InlineData(NotificationKinds.PlatformSecurityAlert)] // va a los operadores de TaxOffix
    public void The_office_list_leaves_out_the_rest(string kind) =>
        Assert.DoesNotContain(NotificationCatalog.MandatoryForStaff, notice => notice.Kind == kind);
}
