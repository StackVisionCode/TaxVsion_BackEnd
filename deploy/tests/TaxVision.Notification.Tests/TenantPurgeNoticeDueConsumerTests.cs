using BuildingBlocks.Messaging.TenantIntegrationEvents;
using BuildingBlocks.Tenancy;
using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.Notification.Application.Consumers;
using TaxVision.Notification.Domain.Catalog;
using TaxVision.Notification.Domain.Notifications;

namespace TaxVision.Notification.Tests;

/// <summary>V2-F5-L09: antes de purgar una oficina cerrada se avisa solo a su dueño, con la fecha de la purga.</summary>
public sealed class TenantPurgeNoticeDueConsumerTests
{
    private static readonly DateTime ClosedAt = new(2025, 12, 4, 15, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task Notifies_only_the_office_owner_with_the_purge_date()
    {
        var kit = new OfficeAdminAlertTestKit("settings.manage");

        await HandleAsync(kit, Notice(TenantPurgeNoticeStages.Upcoming));

        var email = Assert.Single(kit.Gateway.Queued);
        Assert.Equal("owner@office.test", email.To);
        var render = Assert.Single(kit.Scribe.Renders);
        Assert.Equal(TenantPurgeNoticeDueConsumer.EmailEventKey, render.EventKey);
        Assert.Equal(false, render.Variables["is_purge_day"]);
        Assert.NotNull(render.Variables["purge_date"]);
        var row = Assert.Single(kit.InAppRows);
        Assert.Equal(NotificationKinds.TenantPurgeNoticeDue, row.Kind);
        Assert.Equal(OfficeAdminAlertTestKit.Owner, row.RecipientUserId);
    }

    [Theory]
    [InlineData("Unknown")]
    [InlineData(null)]
    public async Task Unknown_stage_or_platform_office_gets_nothing(string? stage)
    {
        var kit = new OfficeAdminAlertTestKit("settings.manage");
        var evt = stage is null
            ? Notice(TenantPurgeNoticeStages.PurgeDay) with
            {
                OfficeTenantId = PlatformTenant.Id,
            }
            : Notice(stage);

        await HandleAsync(kit, evt);

        Assert.Empty(kit.Gateway.Queued);
        Assert.Empty(kit.InAppRows);
    }

    [Fact]
    public void Catalog_declares_a_mandatory_owner_notice_in_both_languages()
    {
        var entry = NotificationCatalog.GetRequired(NotificationKinds.TenantPurgeNoticeDue);

        Assert.True(entry.IsMandatoryFor(NotificationChannel.Email));
        Assert.Contains(NotificationChannel.InApp, entry.AllowedChannels);
        Assert.True(NotificationCopyCatalog.TryGet(NotificationKinds.TenantPurgeNoticeDue, "es", out _));
        Assert.True(NotificationCopyCatalog.TryGet(NotificationKinds.TenantPurgeNoticeDue, "en", out _));
    }

    private static Task HandleAsync(OfficeAdminAlertTestKit kit, TenantPurgeNoticeDueIntegrationEvent evt) =>
        TenantPurgeNoticeDueConsumer.Handle(
            evt,
            kit.Dispatcher.Dispatcher,
            kit.Resolver,
            kit.Emails,
            kit.Scribe,
            kit.Locales,
            kit.Correlation,
            NullLogger<TenantPurgeNoticeDueIntegrationEvent>.Instance,
            CancellationToken.None
        );

    private static TenantPurgeNoticeDueIntegrationEvent Notice(string stage) =>
        new()
        {
            EventId = Guid.Parse("70000000-0000-0000-0000-0000000000a9"),
            TenantId = OfficeAdminAlertTestKit.Office,
            OfficeTenantId = OfficeAdminAlertTestKit.Office,
            OccurredOn = ClosedAt.AddMonths(11),
            CorrelationId = "corr-purge",
            Stage = stage,
            ClosedAtUtc = ClosedAt,
            ExportWindowEndsAtUtc = ClosedAt.AddDays(90),
            PurgeScheduledAtUtc = ClosedAt.AddMonths(12),
        };
}
