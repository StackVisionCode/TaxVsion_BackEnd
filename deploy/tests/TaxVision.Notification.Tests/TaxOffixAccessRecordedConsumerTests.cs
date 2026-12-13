using BuildingBlocks.Messaging.NotificationIntegrationEvents;
using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using TaxVision.Notification.Application.Consumers;
using TaxVision.Notification.Domain.Catalog;
using TaxVision.Notification.Tests.TestDoubles;

namespace TaxVision.Notification.Tests;

/// <summary>F1-10 (PC-03): la oficina sabe que TaxOffix actuó sobre ella, sin notas, IP ni operador.</summary>
public sealed class TaxOffixAccessRecordedConsumerTests
{
    private static readonly Guid TenantId = Guid.NewGuid();

    [Fact]
    public async Task Notifies_owner_and_office_admins_in_app()
    {
        var owner = Guid.NewGuid();
        var admin = Guid.NewGuid();
        var entryId = Guid.NewGuid();
        var harness = new NotificationDispatcherHarness();
        var resolver = new OfficeAlertConsumersTests.AudienceResolver(
            owner,
            new Dictionary<string, IReadOnlyList<Guid>> { ["settings.manage"] = [owner, admin] }
        );

        await TaxOffixAccessRecordedConsumer.Handle(
            new TaxOffixAccessRecordedIntegrationEvent
            {
                TenantId = TenantId,
                AuditEntryId = entryId,
                Action = "tenant.profile.update",
                SourceService = "Tenant",
                TicketId = "SUP-1",
            },
            harness.Dispatcher,
            resolver,
            new OfficeAlertConsumersTests.TestCorrelationContext(),
            CancellationToken.None
        );

        var notices = harness.Publisher.Published.OfType<InAppNotificationRequestedIntegrationEvent>().ToList();
        Assert.Equal(new[] { owner, admin }.Order(), notices.Select(n => n.RecipientUserId).Order());
        Assert.All(
            notices,
            notice =>
            {
                Assert.Equal(NotificationKinds.PlatformTaxOffixAccessRecorded, notice.Kind);
                Assert.Equal(entryId.ToString(), notice.ResourceId);
                Assert.Empty(notice.Params);
                Assert.Equal("TaxOffix accessed your office", notice.FallbackTitle);
            }
        );
        Assert.All(resolver.Validations, validation => Assert.Equal("settings.manage", validation.RequiredCapability));
    }

    [Fact]
    public void Catalog_lists_the_notice_as_a_mandatory_security_notice()
    {
        Assert.True(NotificationCatalog.TryGet(NotificationKinds.PlatformTaxOffixAccessRecorded, out var entry));
        Assert.Equal(NotificationCatalogCategory.Security, entry!.Category);
        Assert.True(entry.IsMandatory);
        Assert.Equal(NotificationResourceType.TaxOffixAccess, entry.ResourceType);
    }
}
