using BuildingBlocks.Authorization;
using BuildingBlocks.Messaging.CloudStorageIntegrationEvents;
using Microsoft.Extensions.Options;
using TaxVision.Notification.Application.Common;
using TaxVision.Notification.Application.Consumers;
using TaxVision.Notification.Domain.Catalog;
using TaxVision.Notification.Domain.Notifications;
using TaxVision.Notification.Tests.TestDoubles;

namespace TaxVision.Notification.Tests;

/// <summary>Avisos de espacio: al dueño y a quien tiene las alertas de almacenamiento; nunca a los clientes.</summary>
public sealed class StorageSpaceAlertConsumersTests
{
    private const long Gb = 1024L * 1024 * 1024;
    private static readonly Guid EventId = Guid.Parse("70000000-0000-0000-0000-000000000055");
    private static readonly DateTime Now = new(2026, 12, 7, 15, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task Eighty_percent_only_rings_the_bell()
    {
        var kit = Kit();

        await StorageUsageLevelReachedConsumer.Handle(Level(80, 8 * Gb), Sender(kit), kit.Correlation, default);

        Assert.Empty(kit.Gateway.Queued);
        Assert.Equal(2, kit.InAppRows.Count);
        Assert.All(kit.InAppRows, row => Assert.Equal(NotificationKinds.CloudStorageRunningLow, row.Kind));
        Assert.All(kit.InAppRows, row => Assert.Equal("80", row.Params["percent"]));
        Assert.All(kit.InAppRows, row => Assert.Equal("2 GB", row.Params["available"]));
        Assert.All(
            kit.InAppRows,
            row => Assert.Equal("Your office is using 80% of its storage: 2 GB of 10 GB left.", row.FallbackBody)
        );
    }

    [Theory]
    [InlineData(95, NotificationKinds.CloudStorageAlmostFull, StorageUsageLevelReachedConsumer.AlmostFullEmailKey)]
    [InlineData(100, NotificationKinds.CloudStorageFull, StorageUsageLevelReachedConsumer.FullEmailKey)]
    public async Task Almost_full_and_full_also_send_an_email_with_the_numbers(int level, string kind, string emailKey)
    {
        var kit = Kit();
        kit.Locales.ByUser[OfficeAdminAlertTestKit.Admin] = "es";

        await StorageUsageLevelReachedConsumer.Handle(
            Level(level, 9 * Gb) with
            {
                ReservedBytes = Gb / 2,
            },
            Sender(kit),
            kit.Correlation,
            default
        );

        Assert.Equal(["admin@office.test", "owner@office.test"], kit.Gateway.Queued.Select(e => e.To).Order());
        Assert.All(kit.InAppRows, row => Assert.Equal(kind, row.Kind));
        Assert.Equal(["En", "Es"], kit.Scribe.Renders.Select(r => (string)r.Variables["language"]!).Distinct().Order());
        Assert.All(
            kit.Scribe.Renders,
            render =>
            {
                Assert.Equal(emailKey, render.EventKey);
                Assert.Equal("10 GB", render.Variables["max_label"]);
                Assert.Equal("9 GB", render.Variables["used_label"]);
                Assert.Equal("512 MB", render.Variables["reserved_label"]);
                Assert.Equal("512 MB", render.Variables["available_label"]);
                Assert.Equal("https://acme.taxoffix.io/storage", render.Variables["storage_url"]);
            }
        );
        Assert.Contains(NotificationChannel.Push, NotificationCatalog.GetRequired(kind).AllowedChannels);
    }

    [Fact]
    public async Task Waiting_files_say_what_waits_since_when_and_how_much_space_is_missing()
    {
        var kit = Kit();

        await HeldFilesWaitingConsumer.Handle(
            new HeldFilesWaitingIntegrationEvent
            {
                EventId = EventId,
                TenantId = OfficeAdminAlertTestKit.Office,
                OccurredOn = Now,
                SignatureCount = 2,
                DocumentCount = 0,
                RecordingCount = 1,
                WaitingBytes = 300L * 1024 * 1024,
                WaitingSinceUtc = Now.AddHours(-3),
                UsedBytes = 10 * Gb - 100L * 1024 * 1024,
                ReservedBytes = 0,
                MaxBytes = 10 * Gb,
            },
            Sender(kit),
            kit.Correlation,
            default
        );

        Assert.All(kit.InAppRows, row => Assert.Equal("3", row.Params["count"]));
        Assert.All(kit.InAppRows, row => Assert.Equal("3 files are waiting for space", row.FallbackTitle));
        var variables = kit.Scribe.Renders[0].Variables;
        Assert.Equal(2, variables["signature_count"]);
        Assert.False(variables.ContainsKey("document_count"));
        Assert.Equal(1, variables["recording_count"]);
        Assert.Equal("200 MB", variables["missing_label"]);
        Assert.NotNull(variables["waiting_since"]);
    }

    [Fact]
    public async Task Saved_files_only_ring_the_bell()
    {
        var kit = Kit();

        await HeldFilesSavedConsumer.Handle(
            new HeldFilesSavedIntegrationEvent
            {
                EventId = EventId,
                TenantId = OfficeAdminAlertTestKit.Office,
                OccurredOn = Now,
                FileCount = 1,
            },
            Sender(kit),
            kit.Correlation,
            default
        );

        Assert.Empty(kit.Gateway.Queued);
        Assert.All(kit.InAppRows, row => Assert.Equal("The waiting file was saved", row.FallbackTitle));
        Assert.Equal(2, kit.InAppRows.Count);
    }

    [Fact]
    public async Task Expiring_recordings_give_the_date_by_bell_and_email()
    {
        var kit = Kit();

        await HeldRecordingsExpiringConsumer.Handle(
            new HeldRecordingsExpiringIntegrationEvent
            {
                EventId = EventId,
                TenantId = OfficeAdminAlertTestKit.Office,
                OccurredOn = Now,
                FileCount = 4,
                DeletesAtUtc = Now.AddDays(7),
            },
            Sender(kit),
            kit.Correlation,
            default
        );

        Assert.Equal(2, kit.Gateway.Queued.Count);
        Assert.All(kit.Scribe.Renders, render => Assert.Equal(4, render.Variables["file_count"]));
        Assert.All(kit.InAppRows, row => Assert.StartsWith("2026-12-14", row.Params["deletesAt"]));
    }

    [Fact]
    public void Rejected_uploads_of_the_same_hour_share_one_notice()
    {
        var office = OfficeAdminAlertTestKit.Office;
        var first = StorageLimitExceededConsumer.HourlyNoticeId(office, Now);

        Assert.Equal(first, StorageLimitExceededConsumer.HourlyNoticeId(office, Now.AddMinutes(59)));
        Assert.NotEqual(first, StorageLimitExceededConsumer.HourlyNoticeId(office, Now.AddHours(1)));
        Assert.NotEqual(first, StorageLimitExceededConsumer.HourlyNoticeId(Guid.NewGuid(), Now));
    }

    [Theory]
    [InlineData(0, "0 MB")]
    [InlineData(10, "1 MB")]
    [InlineData(120L * 1024 * 1024, "120 MB")]
    [InlineData(5153960755, "4.8 GB")]
    [InlineData(1024L * 1024 * 1024 * 1024, "1 TB")]
    public void Sizes_are_short_and_readable(long bytes, string expected) =>
        Assert.Equal(expected, StorageSpaceAlertSender.Size(bytes));

    private static OfficeAdminAlertTestKit Kit() => new(NotificationPermissions.StorageAlerts);

    private static StorageUsageLevelReachedIntegrationEvent Level(int level, long used) =>
        new()
        {
            EventId = EventId,
            TenantId = OfficeAdminAlertTestKit.Office,
            OccurredOn = Now,
            LevelPercent = level,
            UsedBytes = used,
            ReservedBytes = 0,
            MaxBytes = 10 * Gb,
        };

    private static StorageSpaceAlertSender Sender(OfficeAdminAlertTestKit kit) =>
        new(
            kit.Dispatcher.Dispatcher,
            kit.Resolver,
            kit.Emails,
            kit.Scribe,
            kit.Locales,
            new PushLinks(kit.Hosts, Options.Create(new PortalOptions()), null!)
        );
}
