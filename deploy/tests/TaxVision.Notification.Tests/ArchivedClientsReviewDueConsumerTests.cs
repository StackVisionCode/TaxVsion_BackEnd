using BuildingBlocks.Messaging.CustomerIntegrationEvents;
using BuildingBlocks.Tenancy;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TaxVision.Notification.Application.Common;
using TaxVision.Notification.Application.Consumers;
using TaxVision.Notification.Domain.Catalog;
using TaxVision.Notification.Domain.Notifications;

namespace TaxVision.Notification.Tests;

/// <summary>
/// PB-14 (D-95): revisión mensual de clientes archivados sin actividad. Los administradores reciben correo y campana con
/// el enlace a la lista; el aviso no borra nada ni nombra a los clientes.
/// </summary>
public sealed class ArchivedClientsReviewDueConsumerTests
{
    private static readonly Guid ReviewId = Guid.Parse("40000000-0000-0000-0000-0000000000e1");

    [Fact]
    public async Task Notifies_the_office_admins_with_the_link_to_the_list()
    {
        var kit = new OfficeAdminAlertTestKit(ArchivedClientsReviewDueConsumer.AdminPermission);

        await HandleAsync(kit, Due());

        Assert.Equal(["admin@office.test", "owner@office.test"], kit.Gateway.Queued.Select(r => r.To).Order());
        Assert.Equal(2, kit.InAppRows.Count);
        Assert.All(kit.InAppRows, row => Assert.Equal(NotificationKinds.CustomerArchivedClientsReviewDue, row.Kind));
        Assert.All(kit.InAppRows, row => Assert.Equal("12", row.Params["count"]));

        var render = Assert.Single(kit.Scribe.Renders);
        Assert.Equal(ArchivedClientsReviewDueConsumer.EmailEventKey, render.EventKey);
        Assert.Equal(12, render.Variables["client_count"]);
        Assert.Equal(7, render.Variables["inactive_years"]);
        Assert.Equal("https://acme.taxoffix.io/clients/archived-review", render.Variables["action_url"]);
    }

    [Fact]
    public async Task Platform_or_empty_tenant_gets_nothing()
    {
        var kit = new OfficeAdminAlertTestKit(ArchivedClientsReviewDueConsumer.AdminPermission);

        await HandleAsync(kit, Due() with { TenantId = PlatformTenant.Id });
        await HandleAsync(kit, Due() with { TenantId = Guid.Empty });

        Assert.Empty(kit.Gateway.Queued);
        Assert.Empty(kit.InAppRows);
    }

    [Fact]
    public void Catalog_declares_a_mandatory_clients_notice_in_both_languages()
    {
        var entry = NotificationCatalog.GetRequired(NotificationKinds.CustomerArchivedClientsReviewDue);

        Assert.Equal(NotificationCatalogCategory.Clients, entry.Category);
        Assert.True(entry.IsMandatoryFor(NotificationChannel.Email));
        Assert.Contains(NotificationChannel.InApp, entry.AllowedChannels);
        Assert.True(NotificationCopyCatalog.TryGet(NotificationKinds.CustomerArchivedClientsReviewDue, "en", out _));
        Assert.True(NotificationCopyCatalog.TryGet(NotificationKinds.CustomerArchivedClientsReviewDue, "es", out _));
    }

    private static Task HandleAsync(OfficeAdminAlertTestKit kit, ArchivedClientsReviewDueIntegrationEvent evt) =>
        ArchivedClientsReviewDueConsumer.Handle(
            evt,
            kit.Dispatcher.Dispatcher,
            kit.Resolver,
            kit.Emails,
            kit.Scribe,
            kit.Locales,
            new PushLinks(kit.Hosts, Options.Create(new PortalOptions()), null!),
            kit.Correlation,
            NullLogger<ArchivedClientsReviewDueIntegrationEvent>.Instance,
            CancellationToken.None
        );

    private static ArchivedClientsReviewDueIntegrationEvent Due() =>
        new()
        {
            EventId = Guid.Parse("70000000-0000-0000-0000-0000000000e1"),
            TenantId = OfficeAdminAlertTestKit.Office,
            OccurredOn = new DateTime(2026, 12, 11, 15, 0, 0, DateTimeKind.Utc),
            CorrelationId = "corr-archived-review",
            ReviewId = ReviewId,
            Period = 202612,
            StaleCount = 12,
            InactiveYears = 7,
            CutoffUtc = new DateTime(2019, 12, 11, 15, 0, 0, DateTimeKind.Utc),
        };
}
