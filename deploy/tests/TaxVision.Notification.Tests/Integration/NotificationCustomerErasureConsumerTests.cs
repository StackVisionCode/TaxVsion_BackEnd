using BuildingBlocks.CustomerVisibility;
using BuildingBlocks.Messaging.CustomerIntegrationEvents;
using BuildingBlocks.Tenancy;
using BuildingBlocks.Web.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.Notification.Application.Consumers;
using TaxVision.Notification.Domain.Directory;
using TaxVision.Notification.Domain.Emailing.Sending;
using TaxVision.Notification.Domain.Notifications;
using TaxVision.Notification.Domain.Preferences;
using TaxVision.Notification.Domain.Recipients;
using TaxVision.Notification.Infrastructure.Purge;
using Xunit;

namespace TaxVision.Notification.Tests.Integration;

/// <summary>
/// PB-07: "Delete client" en Notification. Los avisos del cliente quedan en el historial sin destinatario, asunto ni
/// cuerpo; se borran sus tokens push, preferencias y directorio. Lo del otro cliente queda intacto. Base propia.
/// </summary>
public sealed class NotificationCustomerErasureConsumerTests : IAsyncLifetime
{
    private const string CustomerEmail = "jane.doe@example.test";
    private const string PortalEmail = "jane.portal@example.test";
    private const string OtherEmail = "other@example.test";

    private readonly NotificationTempDatabase _database = new("ntferase_");
    private readonly Guid _tenantId = Guid.NewGuid();
    private readonly Guid _customerId = Guid.NewGuid();
    private readonly Guid _portalUserId = Guid.NewGuid();
    private readonly Guid _otherCustomerId = Guid.NewGuid();
    private readonly Guid _otherUserId = Guid.NewGuid();
    private readonly Guid _erasureId = Guid.NewGuid();

    public async Task InitializeAsync()
    {
        await _database.CreateAsync();
        await using var db = _database.NewContext();
        db.CustomerPortalAccountProjections.AddRange(
            CustomerPortalAccountProjection.Create(_tenantId, _customerId, _portalUserId),
            CustomerPortalAccountProjection.Create(_tenantId, _otherCustomerId, _otherUserId)
        );
        db.CustomerEmailDirectoryEntries.AddRange(
            CustomerEmailDirectoryEntry.Create(_tenantId, _customerId, CustomerEmail, "Jane Doe"),
            CustomerEmailDirectoryEntry.Create(_tenantId, _otherCustomerId, OtherEmail, "Other Client")
        );
        db.UserEmailDirectoryEntries.AddRange(
            UserEmailDirectoryEntry.Create(_tenantId, _portalUserId, PortalEmail),
            UserEmailDirectoryEntry.Create(_tenantId, _otherUserId, OtherEmail)
        );
        db.CustomerContactPolicyProjections.AddRange(
            CustomerContactPolicyProjection.Create(_tenantId, _customerId, true, true),
            CustomerContactPolicyProjection.Create(_tenantId, _otherCustomerId, true, true)
        );
        db.NotificationLogs.AddRange(
            Log(NotificationChannel.Email, NotificationRecipient.ForEmail(CustomerEmail).Value, "Invoice for Jane Doe"),
            Log(NotificationChannel.Email, NotificationRecipient.ForEmail(PortalEmail).Value, "Welcome Jane"),
            Log(NotificationChannel.InApp, NotificationRecipient.ForUser(_portalUserId), "New message"),
            Log(NotificationChannel.Push, NotificationRecipient.ForPushTarget(_portalUserId), "New message"),
            Log(NotificationChannel.Email, NotificationRecipient.ForEmail(OtherEmail).Value, "Invoice for Other")
        );
        db.PushDeviceTokens.AddRange(
            PushDeviceToken.Register(_tenantId, _portalUserId, PushPlatform.Fcm, "jane-token", "jane-phone").Value,
            PushDeviceToken.Register(_tenantId, _otherUserId, PushPlatform.Fcm, "other-token", "other-phone").Value
        );
        db.UserNotificationPreferences.AddRange(Preference(_portalUserId), Preference(_otherUserId));
        db.OutboundEmailMessages.AddRange(Email(CustomerEmail, "Jane Doe"), Email(OtherEmail, "Other Client"));
        await db.SaveChangesAsync();
    }

    public async Task DisposeAsync() => await _database.DisposeAsync();

    [Fact]
    public async Task Erases_the_customer_and_keeps_the_delivery_history_without_personal_data()
    {
        var ack = await RunAsync(_tenantId, attempt: 1);

        Assert.NotNull(ack);
        Assert.Equal("Notification", ack.Service);
        Assert.Equal(_erasureId, ack.ErasureId);
        // 4 avisos + 1 correo + su destinatario.
        Assert.Equal(6, ack.AnonymizedRecords);
        // Token push, preferencia, 2 entradas de directorio, política de contacto y cuenta de portal.
        Assert.Equal(6, ack.DeletedRecords);
        Assert.Equal([NotificationCustomerErasureParticipant.DeliveryHistory], ack.Retained);

        await using var db = _database.NewContext();
        var logs = await db.NotificationLogs.IgnoreQueryFilters().Where(l => l.TenantId == _tenantId).ToListAsync();
        Assert.Equal(5, logs.Count);
        var other = Assert.Single(logs, l => l.Recipient == OtherEmail);
        Assert.Equal("Invoice for Other", other.Subject);
        Assert.All(
            logs.Where(l => l != other),
            l =>
            {
                Assert.Equal(NotificationCustomerErasureParticipant.ErasedRecipient, l.Recipient);
                Assert.Equal(NotificationCustomerErasureParticipant.ErasedSubject, l.Subject);
                Assert.Null(l.RenderedVariables);
            }
        );

        var push = await db.PushDeviceTokens.IgnoreQueryFilters().Where(t => t.TenantId == _tenantId).ToListAsync();
        Assert.Equal(_otherUserId, Assert.Single(push).UserId);
        var prefs = await db
            .UserNotificationPreferences.IgnoreQueryFilters()
            .Where(p => p.TenantId == _tenantId)
            .ToListAsync();
        Assert.Equal(_otherUserId, Assert.Single(prefs).UserId);
        Assert.False(await db.UserEmailDirectoryEntries.IgnoreQueryFilters().AnyAsync(e => e.UserId == _portalUserId));
        Assert.False(
            await db.CustomerEmailDirectoryEntries.IgnoreQueryFilters().AnyAsync(e => e.CustomerId == _customerId)
        );
        Assert.False(
            await db.CustomerContactPolicyProjections.IgnoreQueryFilters().AnyAsync(e => e.CustomerId == _customerId)
        );
        Assert.False(
            await db.CustomerPortalAccountProjections.IgnoreQueryFilters().AnyAsync(e => e.CustomerId == _customerId)
        );
        Assert.True(
            await db
                .CustomerPortalAccountProjections.IgnoreQueryFilters()
                .AnyAsync(e => e.CustomerId == _otherCustomerId)
        );

        var emails = await db
            .OutboundEmailMessages.IgnoreQueryFilters()
            .Include(m => m.Recipients)
            .Where(m => m.TenantId == _tenantId)
            .ToListAsync();
        Assert.Equal(2, emails.Count);
        var erased = Assert.Single(emails, m => m.Recipients.All(r => r.Address != OtherEmail));
        Assert.Equal(NotificationCustomerErasureParticipant.ErasedSubject, erased.Subject);
        Assert.Equal(string.Empty, erased.HtmlBody);
        Assert.Equal(string.Empty, erased.TextBody);
        var recipient = Assert.Single(erased.Recipients);
        Assert.Equal(NotificationCustomerErasureParticipant.ErasedEmail, recipient.Address);
        Assert.Null(recipient.Name);
        var kept = Assert.Single(emails, m => m != erased);
        Assert.Equal("Invoice for Other Client", kept.Subject);
    }

    [Fact]
    public async Task Second_request_is_harmless()
    {
        await RunAsync(_tenantId, attempt: 1);

        var retry = await RunAsync(_tenantId, attempt: 2);

        Assert.NotNull(retry);
        Assert.Equal(0, retry.DeletedRecords);
        Assert.Equal(0, retry.AnonymizedRecords);
    }

    [Fact]
    public async Task A_late_assignment_snapshot_does_not_bring_the_client_back()
    {
        await RunAsync(_tenantId, attempt: 1);

        await using (var db = _database.NewContext())
            await CustomerAssignmentsProjectionConsumer.Handle(
                new CustomerAssignmentsChangedIntegrationEvent
                {
                    TenantId = _tenantId,
                    CustomerId = _customerId,
                    AssigneeUserIds = [Guid.NewGuid()],
                    Version = DateTime.UtcNow.AddDays(1),
                },
                new CustomerAssignmentProjectionStore(db),
                db,
                new CorrelationContext(),
                CancellationToken.None
            );

        await using var check = _database.NewContext();
        Assert.False(
            await check
                .Set<CustomerAssignmentProjection>()
                .IgnoreQueryFilters()
                .AnyAsync(a => a.TenantId == _tenantId && a.CustomerId == _customerId && a.UserId != Guid.Empty)
        );
    }

    [Fact]
    public async Task Platform_tenant_is_ignored()
    {
        var ack = await RunAsync(PlatformTenant.Id, attempt: 1);

        Assert.Null(ack);
    }

    private async Task<CustomerErasureStepCompletedIntegrationEvent?> RunAsync(Guid tenantId, int attempt)
    {
        await using var db = _database.NewContext();
        return await NotificationCustomerErasureConsumer.Handle(
            new CustomerErasureRequestedIntegrationEvent
            {
                TenantId = tenantId,
                CustomerId = _customerId,
                ErasureId = _erasureId,
                RequestedByUserId = Guid.NewGuid(),
                RequestedAtUtc = DateTime.UtcNow,
                Attempt = attempt,
            },
            new NotificationCustomerErasureParticipant(db),
            db,
            TimeProvider.System,
            NullLogger<ICustomerErasureParticipant>.Instance,
            CancellationToken.None
        );
    }

    private NotificationLog Log(NotificationChannel channel, NotificationRecipient recipient, string subject)
    {
        var log = NotificationLog.Create(_tenantId, channel, recipient, subject, "probe", null, null).Value;
        log.RecordDispatchEvidence("office", 1, """{"clientName":"Jane Doe"}""");
        log.MarkSent();
        return log;
    }

    private UserNotificationPreference Preference(Guid userId) =>
        UserNotificationPreference
            .Create(_tenantId, userId, NotificationCategory.Billing, NotificationChannel.Email, false)
            .Value;

    private OutboundEmailMessage Email(string address, string name) =>
        OutboundEmailMessage
            .Create(
                _tenantId,
                $"Invoice for {name}",
                $"<p>Hello {name}</p>",
                $"Hello {name}",
                EmailPriority.Normal,
                [(address, EmailRecipientKind.To, name)],
                "[]",
                null,
                null,
                null,
                null
            )
            .Value;
}
