using BuildingBlocks.Authorization;
using BuildingBlocks.Messaging.CloudStorageIntegrationEvents;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TaxVision.Notification.Application.Common;
using TaxVision.Notification.Application.Consumers;
using TaxVision.Notification.Domain.Catalog;
using TaxVision.Notification.Domain.Notifications;

namespace TaxVision.Notification.Tests;

/// <summary>
/// F4: External Drive se suspendió, faltan 7 días para revocarlo o se revocó. Avisa al dueño y a quien administra el
/// almacenamiento, campana y correo, cada uno en su idioma, una vez por evento. Nunca lleva datos de la nube externa
/// (correo de la cuenta) y el único enlace es <c>/storage</c>.
/// </summary>
public sealed class CloudConnectionStateChangedConsumerTests
{
    private const string AccountEmail = "office.drive@gmail.test";
    private static readonly Guid EventId = Guid.Parse("70000000-0000-0000-0000-000000000041");
    private static readonly DateTime GraceEnds = new(2026, 12, 30, 0, 0, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData(
        "Suspended",
        NotificationKinds.ExternalDriveSuspended,
        CloudConnectionStateChangedConsumer.SuspendedEmailKey
    )]
    [InlineData(
        "GraceEnding",
        NotificationKinds.ExternalDriveGraceEnding,
        CloudConnectionStateChangedConsumer.GraceEndingEmailKey
    )]
    [InlineData("Revoked", NotificationKinds.ExternalDriveRevoked, CloudConnectionStateChangedConsumer.RevokedEmailKey)]
    public async Task Each_notice_reaches_the_owner_and_storage_admins_by_bell_and_email_in_their_language(
        string notice,
        string kind,
        string emailKey
    )
    {
        var kit = new OfficeAdminAlertTestKit(CloudStoragePermissions.SettingsManage);
        kit.Locales.ByUser[OfficeAdminAlertTestKit.Admin] = "es";

        await HandleAsync(kit, Changed(notice));

        Assert.Equal(["admin@office.test", "owner@office.test"], kit.Gateway.Queued.Select(e => e.To).Order());
        Assert.All(kit.Gateway.Queued, email => Assert.Equal(kind, email.NotificationKind));
        Assert.All(kit.Gateway.Queued, email => Assert.Equal(EventId, email.RelatedEventId));
        Assert.All(kit.Scribe.Renders, render => Assert.Equal(emailKey, render.EventKey));
        Assert.Equal(["En", "Es"], kit.Scribe.Renders.Select(r => (string)r.Variables["language"]!).Distinct().Order());
        Assert.Equal(
            [OfficeAdminAlertTestKit.Owner, OfficeAdminAlertTestKit.Admin],
            kit.InAppRows.Select(row => row.RecipientUserId).Distinct().Order()
        );
        Assert.All(kit.InAppRows, row => Assert.Equal(kind, row.Kind));
        Assert.All(kit.InAppRows, row => Assert.Equal("Google Drive", row.Params["provider"]));
    }

    [Fact]
    public async Task The_notice_carries_no_external_account_data_and_links_only_to_storage()
    {
        var kit = new OfficeAdminAlertTestKit(CloudStoragePermissions.SettingsManage);

        await HandleAsync(kit, Changed("Suspended"));

        var variables = kit.Scribe.Renders[0].Variables;
        Assert.Equal("Google Drive", variables["provider_name"]);
        Assert.Equal("https://acme.taxoffix.io/storage", variables["storage_url"]);
        Assert.NotNull(variables["grace_ends_at"]);
        Assert.DoesNotContain(variables.Values, value => value?.ToString()?.Contains(AccountEmail) == true);
        Assert.All(kit.InAppRows, row => Assert.DoesNotContain(AccountEmail, row.Params.Values));
    }

    [Theory]
    [InlineData("ProviderRejected")]
    [InlineData("Unknown")]
    public async Task Other_notices_send_nothing(string notice)
    {
        var kit = new OfficeAdminAlertTestKit(CloudStoragePermissions.SettingsManage);

        await HandleAsync(kit, Changed(notice));

        Assert.Empty(kit.Gateway.Queued);
        Assert.Empty(kit.InAppRows);
    }

    [Fact]
    public async Task An_event_without_tenant_sends_nothing()
    {
        var kit = new OfficeAdminAlertTestKit(CloudStoragePermissions.SettingsManage);

        await HandleAsync(kit, Changed("Suspended") with { TenantId = Guid.Empty });

        Assert.Empty(kit.Gateway.Queued);
        Assert.Empty(kit.InAppRows);
        Assert.Empty(kit.Scribe.Renders);
    }

    [Fact]
    public void The_catalog_sends_every_external_drive_notice_by_bell_and_email()
    {
        foreach (
            var kind in new[]
            {
                NotificationKinds.ExternalDriveSuspended,
                NotificationKinds.ExternalDriveGraceEnding,
                NotificationKinds.ExternalDriveRevoked,
            }
        )
        {
            var entry = NotificationCatalog.GetRequired(kind);
            Assert.Contains(NotificationChannel.Email, entry.AllowedChannels);
            Assert.Contains(NotificationChannel.InApp, entry.AllowedChannels);
            Assert.True(NotificationCopyCatalog.TryGet(kind, "es", out _));
        }
    }

    private static CloudConnectionStateChangedIntegrationEvent Changed(string notice) =>
        new()
        {
            EventId = EventId,
            TenantId = OfficeAdminAlertTestKit.Office,
            ConnectionId = Guid.Parse("30000000-0000-0000-0000-000000000041"),
            Provider = "google-drive",
            AccountEmail = AccountEmail,
            Notice = notice,
            State = notice == "Revoked" ? "Revoked" : "Suspended",
            Reason = notice == "Revoked" ? "GraceExpired" : "EntitlementLost",
            GraceEndsAtUtc = notice == "Revoked" ? null : GraceEnds,
            AudiencePermission = CloudStoragePermissions.SettingsManage,
            ChangedAtUtc = new DateTime(2026, 11, 30, 12, 0, 0, DateTimeKind.Utc),
        };

    private static Task HandleAsync(OfficeAdminAlertTestKit kit, CloudConnectionStateChangedIntegrationEvent evt) =>
        CloudConnectionStateChangedConsumer.Handle(
            evt,
            kit.Dispatcher.Dispatcher,
            kit.Resolver,
            kit.Emails,
            kit.Scribe,
            kit.Hosts,
            Options.Create(new PortalOptions()),
            kit.Locales,
            kit.Correlation,
            NullLogger<CloudConnectionStateChangedIntegrationEvent>.Instance,
            default
        );
}
