using BuildingBlocks.Authorization;
using BuildingBlocks.Messaging.SignatureIntegrationEvents;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TaxVision.Notification.Application.Common;
using TaxVision.Notification.Application.Consumers.Signature;
using TaxVision.Notification.Domain.Catalog;
using TaxVision.Notification.Domain.Notifications;

namespace TaxVision.Notification.Tests;

/// <summary>
/// F5: un formulario intentó enviar una firma automáticamente y la oficina no tenía cuota. Avisa al dueño y a quien
/// administra las solicitudes de firma, campana y correo en su idioma, con el nombre de la solicitud y nada del
/// cliente. El <c>EventId</c> llega fijo por solicitud: el aviso sale una sola vez por destinatario.
/// </summary>
public sealed class SignatureAutoSendBlockedByQuotaConsumerTests
{
    private static readonly Guid EventId = Guid.Parse("70000000-0000-0000-0000-000000000051");
    private static readonly Guid RequestId = Guid.Parse("40000000-0000-0000-0000-000000000051");

    [Fact]
    public async Task The_owner_and_signature_admins_get_bell_and_email_in_their_language()
    {
        var kit = new OfficeAdminAlertTestKit(SignaturePermissions.RequestManage);
        kit.Locales.ByUser[OfficeAdminAlertTestKit.Admin] = "es";

        await HandleAsync(kit, Blocked());

        Assert.Equal(["admin@office.test", "owner@office.test"], kit.Gateway.Queued.Select(e => e.To).Order());
        Assert.All(
            kit.Gateway.Queued,
            email => Assert.Equal(NotificationKinds.SignatureAutoSendBlockedByQuota, email.NotificationKind)
        );
        Assert.All(kit.Gateway.Queued, email => Assert.Equal(EventId, email.RelatedEventId));
        Assert.All(
            kit.Scribe.Renders,
            render => Assert.Equal(SignatureAutoSendBlockedByQuotaConsumer.EmailEventKey, render.EventKey)
        );
        Assert.Equal(["En", "Es"], kit.Scribe.Renders.Select(r => (string)r.Variables["language"]!).Distinct().Order());
        var variables = kit.Scribe.Renders[0].Variables;
        Assert.Equal("2025 Tax organizer", variables["request_title"]);
        Assert.Equal($"https://acme.taxoffix.io/signature/requests/{RequestId:D}", variables["request_url"]);
        Assert.NotNull(variables["resets_at"]);
        Assert.Equal(
            [OfficeAdminAlertTestKit.Owner, OfficeAdminAlertTestKit.Admin],
            kit.InAppRows.Select(row => row.RecipientUserId).Order()
        );
        Assert.All(kit.InAppRows, row => Assert.Equal("2025 Tax organizer", row.Params["title"]));
        Assert.All(kit.InAppRows, row => Assert.Equal(EventId, row.SourceEventId));
    }

    [Fact]
    public async Task An_event_without_tenant_sends_nothing()
    {
        var kit = new OfficeAdminAlertTestKit(SignaturePermissions.RequestManage);

        await HandleAsync(kit, Blocked() with { TenantId = Guid.Empty });

        Assert.Empty(kit.Gateway.Queued);
        Assert.Empty(kit.InAppRows);
    }

    [Fact]
    public void The_catalog_sends_it_by_bell_and_email_with_both_languages()
    {
        var entry = NotificationCatalog.GetRequired(NotificationKinds.SignatureAutoSendBlockedByQuota);

        Assert.Contains(NotificationChannel.Email, entry.AllowedChannels);
        Assert.Contains(NotificationChannel.InApp, entry.AllowedChannels);
        Assert.True(NotificationCopyCatalog.TryGet(NotificationKinds.SignatureAutoSendBlockedByQuota, "es", out _));
    }

    private static SignatureAutoSendBlockedByQuotaIntegrationEvent Blocked() =>
        new()
        {
            EventId = EventId,
            TenantId = OfficeAdminAlertTestKit.Office,
            SignatureRequestId = RequestId,
            Title = "2025 Tax organizer",
            Limit = 50,
            PeriodEndUtc = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc),
        };

    private static Task HandleAsync(OfficeAdminAlertTestKit kit, SignatureAutoSendBlockedByQuotaIntegrationEvent evt) =>
        SignatureAutoSendBlockedByQuotaConsumer.Handle(
            evt,
            kit.Dispatcher.Dispatcher,
            kit.Resolver,
            kit.Emails,
            kit.Scribe,
            kit.Hosts,
            Options.Create(new PortalOptions()),
            kit.Locales,
            kit.Correlation,
            NullLogger<SignatureAutoSendBlockedByQuotaIntegrationEvent>.Instance,
            default
        );
}
