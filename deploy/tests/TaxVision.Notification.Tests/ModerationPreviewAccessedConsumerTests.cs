using BuildingBlocks.Authorization;
using BuildingBlocks.Messaging.CloudStorageIntegrationEvents;
using BuildingBlocks.Messaging.NotificationIntegrationEvents;
using TaxVision.Notification.Application.Consumers;
using TaxVision.Notification.Domain.Catalog;
using TaxVision.Notification.Tests.TestDoubles;

namespace TaxVision.Notification.Tests;

/// <summary>V2-F2-L08 (DV2-16): la oficina sabe que un operador abrió la vista previa de uno de sus archivos.</summary>
public sealed class ModerationPreviewAccessedConsumerTests
{
    private static readonly Guid TenantId = Guid.NewGuid();

    [Fact]
    public async Task Notifies_office_admins_without_file_name()
    {
        var owner = Guid.NewGuid();
        var subscriber = Guid.NewGuid();
        var fileId = Guid.NewGuid();
        var harness = new NotificationDispatcherHarness();
        var resolver = new OfficeAlertConsumersTests.AudienceResolver(
            owner,
            new Dictionary<string, IReadOnlyList<Guid>>
            {
                [NotificationPermissions.StorageAlerts] = [owner, subscriber],
            }
        );

        await ModerationPreviewAccessedConsumer.Handle(
            new ModerationPreviewAccessedIntegrationEvent { TenantId = TenantId, FileId = fileId },
            harness.Dispatcher,
            resolver,
            new OfficeAlertConsumersTests.TestCorrelationContext(),
            CancellationToken.None
        );

        var notices = harness.Publisher.Published.OfType<InAppNotificationRequestedIntegrationEvent>().ToList();
        Assert.Equal(new[] { owner, subscriber }.Order(), notices.Select(n => n.RecipientUserId).Order());
        Assert.All(
            notices,
            notice =>
            {
                Assert.Equal(NotificationKinds.CloudStorageModerationPreviewAccessed, notice.Kind);
                Assert.Equal(fileId.ToString(), notice.ResourceId);
                Assert.Empty(notice.Params);
                Assert.Equal("A platform reviewer opened a file", notice.FallbackTitle);
            }
        );
        Assert.All(
            resolver.Validations,
            validation => Assert.Equal(CloudStoragePermissions.SettingsManage, validation.RequiredCapability)
        );
    }
}
