using BuildingBlocks.Messaging.AuthIntegrationEvents;
using BuildingBlocks.Tenancy;
using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.Notification.Application.Consumers;
using TaxVision.Notification.Domain.Catalog;
using TaxVision.Notification.Domain.Notifications;

namespace TaxVision.Notification.Tests;

/// <summary>
/// V2-F3-L03: cuando seguridad corta todas las sesiones de una oficina, se avisa a sus administradores (dueño y quien
/// tiene settings.manage) con el conteo, sin el detalle del incidente ni quién lo hizo.
/// </summary>
public sealed class OfficeSessionsRevokedNoticeConsumerTests
{
    private static readonly DateTime RevokedAt = new(2026, 12, 3, 16, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task Notifies_office_admins_with_the_count()
    {
        var kit = new OfficeAdminAlertTestKit(OfficeSessionsRevokedNoticeConsumer.AdminPermission);

        await HandleAsync(kit, Revoked());

        Assert.Equal(["admin@office.test", "owner@office.test"], kit.Gateway.Queued.Select(r => r.To).Order());
        Assert.All(kit.Gateway.Queued, email => Assert.Equal(Revoked().EventId, email.RelatedEventId));
        var render = Assert.Single(kit.Scribe.Renders);
        Assert.Equal(OfficeSessionsRevokedNoticeConsumer.EmailEventKey, render.EventKey);
        Assert.Equal(7, render.Variables["revoked_count"]);
        Assert.NotNull(render.Variables["revoked_at"]);
        Assert.DoesNotContain(
            render.Variables.Keys,
            key =>
                key.Contains("incident", StringComparison.OrdinalIgnoreCase)
                || key.Contains("user", StringComparison.OrdinalIgnoreCase)
        );
        Assert.Equal(2, kit.InAppRows.Count);
        Assert.All(kit.InAppRows, row => Assert.Equal(NotificationKinds.AuthOfficeSessionsRevoked, row.Kind));
    }

    [Fact]
    public async Task Platform_office_gets_nothing()
    {
        var kit = new OfficeAdminAlertTestKit(OfficeSessionsRevokedNoticeConsumer.AdminPermission);

        await HandleAsync(kit, Revoked() with { TenantId = PlatformTenant.Id });

        Assert.Empty(kit.Gateway.Queued);
        Assert.Empty(kit.InAppRows);
    }

    [Fact]
    public void Catalog_declares_a_mandatory_security_notice_in_both_languages()
    {
        var entry = NotificationCatalog.GetRequired(NotificationKinds.AuthOfficeSessionsRevoked);

        Assert.Equal(NotificationCatalogCategory.Security, entry.Category);
        Assert.True(entry.IsMandatoryFor(NotificationChannel.Email));
        Assert.Contains(NotificationChannel.InApp, entry.AllowedChannels);
        Assert.True(NotificationCopyCatalog.TryGet(NotificationKinds.AuthOfficeSessionsRevoked, "es", out _));
        Assert.True(NotificationCopyCatalog.TryGet(NotificationKinds.AuthOfficeSessionsRevoked, "en", out _));
    }

    private static Task HandleAsync(OfficeAdminAlertTestKit kit, OfficeSessionsRevokedIntegrationEvent evt) =>
        OfficeSessionsRevokedNoticeConsumer.Handle(
            evt,
            kit.Dispatcher.Dispatcher,
            kit.Resolver,
            kit.Emails,
            kit.Scribe,
            kit.Locales,
            kit.Correlation,
            NullLogger<OfficeSessionsRevokedIntegrationEvent>.Instance,
            CancellationToken.None
        );

    private static OfficeSessionsRevokedIntegrationEvent Revoked() =>
        new()
        {
            EventId = Guid.Parse("70000000-0000-0000-0000-0000000000f1"),
            TenantId = OfficeAdminAlertTestKit.Office,
            OccurredOn = RevokedAt,
            CorrelationId = "corr-contain",
            GrantId = Guid.Parse("40000000-0000-0000-0000-0000000000f1"),
            RevokedSessionCount = 7,
        };
}
