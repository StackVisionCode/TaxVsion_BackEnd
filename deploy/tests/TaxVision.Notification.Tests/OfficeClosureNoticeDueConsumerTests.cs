using BuildingBlocks.Messaging.SubscriptionIntegrationEvents;
using BuildingBlocks.Tenancy;
using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.Notification.Application.Consumers;
using TaxVision.Notification.Domain.Catalog;
using TaxVision.Notification.Domain.Notifications;

namespace TaxVision.Notification.Tests;

/// <summary>
/// CP-03 (D-12): la oficina que canceló o no pagó se cierra pronto; el aviso va al dueño y a todos los administradores.
/// </summary>
public sealed class OfficeClosureNoticeDueConsumerTests
{
    private static readonly DateTime ClosesAt = new(2027, 6, 1, 15, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task Notifies_the_owner_and_every_administrator_with_the_closing_date()
    {
        var kit = new OfficeAdminAlertTestKit("settings.manage");

        await HandleAsync(kit, Notice());

        Assert.Equal(["admin@office.test", "owner@office.test"], kit.Gateway.Queued.Select(email => email.To).Order());
        var render = kit.Scribe.Renders.First();
        Assert.Equal(OfficeClosureNoticeDueConsumer.EmailEventKey, render.EventKey);
        Assert.Equal(true, render.Variables["is_non_payment"]);
        Assert.Equal("7", render.Variables["days_before"]);
        Assert.NotNull(render.Variables["closes_date"]);
        Assert.Equal(
            [OfficeAdminAlertTestKit.Owner, OfficeAdminAlertTestKit.Admin],
            kit.InAppRows.Select(row => row.RecipientUserId).Order()
        );
        Assert.All(kit.InAppRows, row => Assert.Equal(NotificationKinds.SubscriptionOfficeClosureNoticeDue, row.Kind));
    }

    // D-78: la prueba vencida sin pago no es impago; el correo lo dice con su propio texto.
    [Fact]
    public async Task An_expired_trial_is_told_apart_from_non_payment()
    {
        var kit = new OfficeAdminAlertTestKit("settings.manage");

        await HandleAsync(kit, Notice() with { Cause = "TrialExpired", DaysBefore = 1 });

        var render = kit.Scribe.Renders.First();
        Assert.Equal(true, render.Variables["is_trial_ended"]);
        Assert.Equal(false, render.Variables["is_non_payment"]);
        Assert.Equal("1", render.Variables["days_before"]);
    }

    [Fact]
    public async Task The_platform_office_gets_nothing()
    {
        var kit = new OfficeAdminAlertTestKit("settings.manage");

        await HandleAsync(kit, Notice() with { OfficeTenantId = PlatformTenant.Id });

        Assert.Empty(kit.Gateway.Queued);
        Assert.Empty(kit.InAppRows);
    }

    [Fact]
    public void Catalog_declares_a_mandatory_notice_in_both_languages()
    {
        var entry = NotificationCatalog.GetRequired(NotificationKinds.SubscriptionOfficeClosureNoticeDue);

        Assert.True(entry.IsMandatoryFor(NotificationChannel.Email));
        Assert.Contains(NotificationChannel.InApp, entry.AllowedChannels);
        Assert.True(NotificationCopyCatalog.TryGet(NotificationKinds.SubscriptionOfficeClosureNoticeDue, "es", out _));
        Assert.True(NotificationCopyCatalog.TryGet(NotificationKinds.SubscriptionOfficeClosureNoticeDue, "en", out _));
    }

    private static Task HandleAsync(OfficeAdminAlertTestKit kit, OfficeClosureNoticeDueIntegrationEvent evt) =>
        OfficeClosureNoticeDueConsumer.Handle(
            evt,
            kit.Dispatcher.Dispatcher,
            kit.Resolver,
            kit.Emails,
            kit.Scribe,
            kit.Locales,
            kit.Correlation,
            NullLogger<OfficeClosureNoticeDueIntegrationEvent>.Instance,
            CancellationToken.None
        );

    private static OfficeClosureNoticeDueIntegrationEvent Notice() =>
        new()
        {
            EventId = Guid.Parse("70000000-0000-0000-0000-0000000000c3"),
            TenantId = OfficeAdminAlertTestKit.Office,
            OfficeTenantId = OfficeAdminAlertTestKit.Office,
            OccurredOn = ClosesAt.AddDays(-7),
            CorrelationId = "corr-closure",
            ClosesAtUtc = ClosesAt,
            DaysBefore = 7,
            Cause = "NonPayment",
        };
}
