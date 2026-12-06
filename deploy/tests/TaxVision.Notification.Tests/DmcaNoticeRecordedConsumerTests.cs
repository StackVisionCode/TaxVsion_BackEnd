using System.Reflection;
using BuildingBlocks.Authorization;
using BuildingBlocks.Messaging.CloudStorageIntegrationEvents;
using BuildingBlocks.Tenancy;
using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.Notification.Application.Abstractions;
using TaxVision.Notification.Application.Consumers;
using TaxVision.Notification.Domain.Catalog;
using TaxVision.Notification.Domain.Notifications;

namespace TaxVision.Notification.Tests;

/// <summary>
/// V2-F8-L10: un operador registró un aviso DMCA contra un archivo de la oficina; el TenantAdmin (dueño y quien tiene
/// settings.manage) recibe correo y campana: qué archivo (id y categoría, sin nombre), que quedó retirado y cómo
/// contranotificar.
/// </summary>
public sealed class DmcaNoticeRecordedConsumerTests
{
    private static readonly Guid NoticeId = Guid.Parse("40000000-0000-0000-0000-0000000000d1");
    private static readonly Guid FileId = Guid.Parse("50000000-0000-0000-0000-0000000000d1");

    [Fact]
    public async Task Notifies_the_office_admins_by_email_and_bell()
    {
        var kit = new OfficeAdminAlertTestKit(DmcaNoticeRecordedConsumer.AdminPermission);

        await HandleAsync(kit, Recorded());

        Assert.Equal(["admin@office.test", "owner@office.test"], kit.Gateway.Queued.Select(r => r.To).Order());
        Assert.All(kit.Gateway.Queued, email => Assert.Equal(Recorded().EventId, email.RelatedEventId));
        Assert.Equal(2, kit.InAppRows.Count);
        Assert.All(kit.InAppRows, row => Assert.Equal(NotificationKinds.CloudStorageDmcaNoticeRecorded, row.Kind));
        Assert.All(kit.InAppRows, row => Assert.Equal(FileId.ToString(), row.ResourceId));
    }

    [Fact]
    public async Task Email_names_the_file_by_id_and_category_only()
    {
        var kit = new OfficeAdminAlertTestKit(DmcaNoticeRecordedConsumer.AdminPermission);

        await HandleAsync(kit, Recorded());

        var render = Assert.Single(kit.Scribe.Renders);
        Assert.Equal(DmcaNoticeRecordedConsumer.EmailEventKey, render.EventKey);
        Assert.Equal(NoticeId.ToString(), render.Variables["notice_reference"]);
        Assert.Equal(FileId.ToString(), render.Variables["file_reference"]);
        Assert.Equal("Images", render.Variables["category"]);
        Assert.NotNull(render.Variables["recorded_at"]);
        Assert.DoesNotContain(render.Variables.Keys, key => key.Contains("name", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Legal_managers_also_get_the_notice_once()
    {
        var legal = Guid.Parse("11111111-1111-4111-8111-111111111193");
        var kit = new OfficeAdminAlertTestKit(DmcaNoticeRecordedConsumer.AdminPermission);
        var resolver = new OfficeAlertConsumersTests.AudienceResolver(
            OfficeAdminAlertTestKit.Owner,
            new Dictionary<string, IReadOnlyList<Guid>>
            {
                [DmcaNoticeRecordedConsumer.AdminPermission] =
                [
                    OfficeAdminAlertTestKit.Owner,
                    OfficeAdminAlertTestKit.Admin,
                ],
                [CloudStoragePermissions.LegalManage] = [OfficeAdminAlertTestKit.Admin, legal],
            }
        );
        var emails = new MapEmails(
            new Dictionary<Guid, string>
            {
                [OfficeAdminAlertTestKit.Owner] = "owner@office.test",
                [OfficeAdminAlertTestKit.Admin] = "admin@office.test",
                [legal] = "legal@office.test",
            }
        );

        await DmcaNoticeRecordedConsumer.Handle(
            Recorded(),
            kit.Dispatcher.Dispatcher,
            resolver,
            emails,
            kit.Scribe,
            kit.Locales,
            kit.Correlation,
            NullLogger<DmcaNoticeRecordedIntegrationEvent>.Instance,
            CancellationToken.None
        );

        Assert.Equal(
            ["admin@office.test", "legal@office.test", "owner@office.test"],
            kit.Gateway.Queued.Select(r => r.To).Order()
        );
        Assert.Equal(3, kit.InAppRows.Count);
        Assert.Contains(
            resolver.Validations,
            v => v.RequiredCapability == CloudStoragePermissions.LegalManage && v.RequiredModule is not null
        );
    }

    [Fact]
    public void The_old_takedown_event_no_longer_sends_a_second_notice()
    {
        // El aviso del DMCA lo manda solo DmcaNoticeRecordedConsumer; el evento viejo sigue para otros servicios.
        var handlers = typeof(DmcaNoticeRecordedConsumer)
            .Assembly.GetTypes()
            .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.Instance))
            .Where(m =>
                m.Name is "Handle" or "HandleAsync"
                && m.GetParameters().FirstOrDefault()?.ParameterType
                    == typeof(FileBlockedByDmcaTakedownIntegrationEvent)
            )
            .Select(m => m.DeclaringType!.FullName)
            .ToArray();

        Assert.Empty(handlers);
    }

    [Fact]
    public async Task Platform_or_empty_tenant_gets_nothing()
    {
        var kit = new OfficeAdminAlertTestKit(DmcaNoticeRecordedConsumer.AdminPermission);

        await HandleAsync(kit, Recorded() with { TenantId = PlatformTenant.Id });
        await HandleAsync(kit, Recorded() with { TenantId = Guid.Empty });

        Assert.Empty(kit.Gateway.Queued);
        Assert.Empty(kit.InAppRows);
    }

    [Fact]
    public void Catalog_declares_a_mandatory_storage_notice_in_both_languages()
    {
        var entry = NotificationCatalog.GetRequired(NotificationKinds.CloudStorageDmcaNoticeRecorded);

        Assert.Equal(NotificationCatalogCategory.DocumentsStorage, entry.Category);
        Assert.True(entry.IsMandatoryFor(NotificationChannel.Email));
        Assert.Contains(NotificationChannel.InApp, entry.AllowedChannels);
        Assert.True(NotificationCopyCatalog.TryGet(NotificationKinds.CloudStorageDmcaNoticeRecorded, "en", out _));
        Assert.True(NotificationCopyCatalog.TryGet(NotificationKinds.CloudStorageDmcaNoticeRecorded, "es", out _));
    }

    private static Task HandleAsync(OfficeAdminAlertTestKit kit, DmcaNoticeRecordedIntegrationEvent evt) =>
        DmcaNoticeRecordedConsumer.Handle(
            evt,
            kit.Dispatcher.Dispatcher,
            kit.Resolver,
            kit.Emails,
            kit.Scribe,
            kit.Locales,
            kit.Correlation,
            NullLogger<DmcaNoticeRecordedIntegrationEvent>.Instance,
            CancellationToken.None
        );

    private static DmcaNoticeRecordedIntegrationEvent Recorded() =>
        new()
        {
            EventId = Guid.Parse("70000000-0000-0000-0000-0000000000d1"),
            TenantId = OfficeAdminAlertTestKit.Office,
            OccurredOn = new DateTime(2026, 12, 4, 15, 0, 0, DateTimeKind.Utc),
            CorrelationId = "corr-dmca",
            NoticeId = NoticeId,
            FileId = FileId,
            Category = "Images",
            RecordedAtUtc = new DateTime(2026, 12, 4, 15, 0, 0, DateTimeKind.Utc),
        };

    private sealed class MapEmails(IReadOnlyDictionary<Guid, string> byUser) : IUserEmailResolver
    {
        public Task<string?> ResolveAsync(Guid tenantId, Guid userId, CancellationToken ct = default) =>
            Task.FromResult(byUser.TryGetValue(userId, out var email) ? email : null);
    }
}
