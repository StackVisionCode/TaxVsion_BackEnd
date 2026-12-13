using BuildingBlocks.Messaging;
using BuildingBlocks.Tenancy;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TaxVision.Notification.Application.Abstractions;
using TaxVision.Notification.Application.Common;
using TaxVision.Notification.Application.Consumers;
using TaxVision.Notification.Domain.Catalog;
using TaxVision.Notification.Domain.Notifications;

namespace TaxVision.Notification.Tests;

/// <summary>
/// CP-08 (D-45): al cerrarse la oficina, el dueño y todos los administradores reciben un correo con el enlace a la
/// pantalla de exportación de la oficina cerrada y la fecha hasta la que pueden exportar. Suspender o reactivar no avisa.
/// </summary>
public sealed class OfficeClosedAdminNoticeConsumerTests
{
    private static readonly DateTime ClosedAt = new(2027, 1, 10, 15, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime ExportEnds = new(2027, 2, 9, 15, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task Closing_the_office_emails_the_owner_and_every_administrator_with_the_export_link_and_date()
    {
        var kit = new OfficeAdminAlertTestKit("settings.manage");

        await HandleAsync(kit, Closed());

        Assert.Equal(["admin@office.test", "owner@office.test"], kit.Gateway.Queued.Select(email => email.To).Order());
        Assert.All(
            kit.Gateway.Queued,
            email => Assert.Equal(NotificationKinds.TenantOfficeClosed, email.NotificationKind)
        );
        var render = kit.Scribe.Renders.First();
        Assert.Equal(OfficeClosedAdminNoticeConsumer.EmailEventKey, render.EventKey);
        Assert.Equal("https://acme.taxoffix.io/blocked/closed-office", render.Variables["export_url"]);
        var until = Assert.IsType<Dictionary<string, object?>>(render.Variables["export_until_date"]);
        Assert.Equal("2027-02-09", until["$date"]);
        // La oficina cerrada no tiene campana: solo correo.
        Assert.Empty(kit.InAppRows);
    }

    [Theory]
    [InlineData("Suspended", false, false)]
    [InlineData("Suspended", false, true)]
    [InlineData("Active", true, false)]
    [InlineData("Closed", false, false)]
    public async Task Suspending_reactivating_or_closing_without_an_export_window_sends_nothing(
        string status,
        bool isActive,
        bool withWindow
    )
    {
        var kit = new OfficeAdminAlertTestKit("settings.manage");

        await HandleAsync(
            kit,
            Closed() with
            {
                Status = status,
                IsActive = isActive,
                ExportWindowEndsAtUtc = withWindow ? ExportEnds : null,
            }
        );

        Assert.Empty(kit.Gateway.Queued);
        Assert.Empty(kit.Scribe.Renders);
    }

    [Fact]
    public async Task A_republished_closure_keeps_the_same_notice_id_so_nobody_gets_it_twice()
    {
        var kit = new OfficeAdminAlertTestKit("settings.manage");

        await HandleAsync(kit, Closed());
        await HandleAsync(kit, Closed() with { EventId = Guid.NewGuid(), CorrelationId = "corr-republish" });

        Assert.Equal(4, kit.Gateway.Queued.Count);
        var noticeId = Assert.Single(kit.Gateway.Queued.Select(email => email.RelatedEventId).Distinct());
        Assert.NotEqual(Closed().EventId, noticeId);
    }

    [Fact]
    public async Task Without_the_office_host_the_email_still_goes_out_without_the_button()
    {
        var kit = new OfficeAdminAlertTestKit("settings.manage");

        await HandleAsync(kit, Closed(), hosts: new FakeTenantHostResolver());

        Assert.Equal(2, kit.Gateway.Queued.Count);
        Assert.Null(kit.Scribe.Renders.First().Variables["export_url"]);
    }

    [Fact]
    public async Task An_export_window_already_over_sends_nothing()
    {
        var kit = new OfficeAdminAlertTestKit("settings.manage");

        await HandleAsync(kit, Closed(), now: ExportEnds.AddMinutes(1));

        Assert.Empty(kit.Gateway.Queued);
    }

    [Fact]
    public async Task The_platform_office_gets_nothing()
    {
        var kit = new OfficeAdminAlertTestKit("settings.manage");

        await HandleAsync(kit, Closed() with { ChangedTenantId = PlatformTenant.Id, TenantId = PlatformTenant.Id });

        Assert.Empty(kit.Gateway.Queued);
    }

    [Fact]
    public void Catalog_declares_a_mandatory_email_only_notice()
    {
        var entry = NotificationCatalog.GetRequired(NotificationKinds.TenantOfficeClosed);

        Assert.True(entry.AllowedChannels.SetEquals([NotificationChannel.Email]));
        Assert.True(entry.IsMandatoryFor(NotificationChannel.Email));
    }

    private static Task HandleAsync(
        OfficeAdminAlertTestKit kit,
        TenantStatusChangedIntegrationEvent evt,
        ITenantHostResolver? hosts = null,
        DateTime? now = null
    ) =>
        OfficeClosedAdminNoticeConsumer.Handle(
            evt,
            kit.Dispatcher.Dispatcher,
            kit.Resolver,
            kit.Emails,
            kit.Scribe,
            kit.Locales,
            hosts ?? kit.Hosts,
            Options.Create(new PortalOptions()),
            new FixedClock(now ?? ClosedAt),
            kit.Correlation,
            NullLogger<TenantStatusChangedIntegrationEvent>.Instance,
            CancellationToken.None
        );

    private static TenantStatusChangedIntegrationEvent Closed() =>
        new()
        {
            EventId = Guid.Parse("70000000-0000-0000-0000-0000000000c8"),
            TenantId = OfficeAdminAlertTestKit.Office,
            ChangedTenantId = OfficeAdminAlertTestKit.Office,
            OccurredOn = ClosedAt,
            CorrelationId = "corr-closed",
            Status = "Closed",
            IsActive = false,
            TenantVersion = 7,
            ExportWindowEndsAtUtc = ExportEnds,
        };

    private sealed class FixedClock(DateTime nowUtc) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(nowUtc, TimeSpan.Zero);
    }
}
