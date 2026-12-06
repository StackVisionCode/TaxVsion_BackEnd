using BuildingBlocks.Messaging.AuthIntegrationEvents;
using BuildingBlocks.Messaging.NotificationIntegrationEvents;
using BuildingBlocks.Tenancy;
using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.Notification.Application.Consumers;
using TaxVision.Notification.Domain.Catalog;
using TaxVision.Notification.Domain.Notifications;

namespace TaxVision.Notification.Tests;

/// <summary>
/// V2-F3-L02 (DV2-05): cuando la concesión de emergencia sobre una oficina se activa o termina, se avisa a sus
/// administradores (dueño y quien tiene settings.manage), sin el detalle del incidente ni quién la pidió.
/// </summary>
public sealed class EmergencyAccessOfficeNoticeConsumerTests
{
    private static readonly Guid GrantId = Guid.Parse("40000000-0000-0000-0000-0000000000e1");
    private static readonly DateTime ExpiresAt = new(2026, 12, 3, 17, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task Activation_notifies_office_admins_without_incident_details()
    {
        var kit = new OfficeAdminAlertTestKit(EmergencyAccessOfficeNoticeConsumer.AdminPermission);

        await HandleAsync(kit, Changed("Active"));

        Assert.Equal(["admin@office.test", "owner@office.test"], kit.Gateway.Queued.Select(r => r.To).Order());
        Assert.All(kit.Gateway.Queued, email => Assert.Equal(Changed("Active").EventId, email.RelatedEventId));
        var render = Assert.Single(kit.Scribe.Renders);
        var variables = render.Variables;
        Assert.Equal(EmergencyAccessOfficeNoticeConsumer.EmailEventKey, render.EventKey);
        Assert.Equal("started", variables["change"]);
        Assert.NotNull(variables["expires_at"]);
        Assert.DoesNotContain(
            variables.Keys,
            key =>
                key.Contains("incident", StringComparison.OrdinalIgnoreCase)
                || key.Contains("user", StringComparison.OrdinalIgnoreCase)
        );
        Assert.Equal(2, kit.InAppRows.Count);
        Assert.All(kit.InAppRows, row => Assert.Equal(NotificationKinds.AuthEmergencyAccessStarted, row.Kind));
    }

    [Theory]
    [InlineData("Expired")]
    [InlineData("Revoked")]
    [InlineData("Released")]
    public async Task End_of_access_sends_the_ended_notice(string status)
    {
        var kit = new OfficeAdminAlertTestKit(EmergencyAccessOfficeNoticeConsumer.AdminPermission);

        await HandleAsync(kit, Changed(status));

        var variables = Assert.Single(kit.Scribe.Renders).Variables;
        Assert.Equal("ended", variables["change"]);
        Assert.NotNull(variables["ended_at"]);
        Assert.All(kit.InAppRows, row => Assert.Equal(NotificationKinds.AuthEmergencyAccessEnded, row.Kind));
    }

    [Fact]
    public async Task Platform_or_unknown_status_gets_nothing()
    {
        var kit = new OfficeAdminAlertTestKit(EmergencyAccessOfficeNoticeConsumer.AdminPermission);

        await HandleAsync(kit, Changed("Active") with { TenantId = PlatformTenant.Id });
        await HandleAsync(kit, Changed("Requested"));

        Assert.Empty(kit.Gateway.Queued);
        Assert.Empty(kit.InAppRows);
    }

    [Fact]
    public void Catalog_declares_mandatory_security_notices_in_both_languages()
    {
        foreach (
            var kind in new[]
            {
                NotificationKinds.AuthEmergencyAccessStarted,
                NotificationKinds.AuthEmergencyAccessEnded,
            }
        )
        {
            var entry = NotificationCatalog.GetRequired(kind);
            Assert.Equal(NotificationCatalogCategory.Security, entry.Category);
            Assert.True(entry.IsMandatoryFor(NotificationChannel.Email));
            Assert.Contains(NotificationChannel.InApp, entry.AllowedChannels);
            Assert.True(NotificationCopyCatalog.TryGet(kind, "es", out _));
            Assert.True(NotificationCopyCatalog.TryGet(kind, "en", out _));
        }
    }

    private static Task HandleAsync(OfficeAdminAlertTestKit kit, EmergencyAccessGrantChangedIntegrationEvent evt) =>
        EmergencyAccessOfficeNoticeConsumer.Handle(
            evt,
            kit.Dispatcher.Dispatcher,
            kit.Resolver,
            kit.Emails,
            kit.Scribe,
            kit.Locales,
            kit.Correlation,
            NullLogger<EmergencyAccessGrantChangedIntegrationEvent>.Instance,
            CancellationToken.None
        );

    private static EmergencyAccessGrantChangedIntegrationEvent Changed(string status) =>
        new()
        {
            EventId = Guid.Parse(
                status == "Active" ? "70000000-0000-0000-0000-0000000000e1" : "70000000-0000-0000-0000-0000000000e2"
            ),
            TenantId = OfficeAdminAlertTestKit.Office,
            CorrelationId = "corr-grant",
            GrantId = GrantId,
            Status = status,
            Capability = "IncidentContainment",
            ActivatedAtUtc = ExpiresAt.AddHours(-1),
            ExpiresAtUtc = ExpiresAt,
            EndedAtUtc = status == "Active" ? null : ExpiresAt,
        };
}
