extern alias BbTesting;
using BbTesting::TaxVision.BuildingBlocks.Testing.Integration;

using BuildingBlocks.CustomerVisibility;
using BuildingBlocks.Messaging.CustomerIntegrationEvents;
using BuildingBlocks.Tenancy;
using BuildingBlocks.Web.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.Correspondence.Application.Purge;
using TaxVision.Correspondence.Domain.Compose;
using TaxVision.Correspondence.Domain.Delivery;
using TaxVision.Correspondence.Domain.Inbox;
using TaxVision.Correspondence.Domain.Projections;
using TaxVision.Correspondence.Domain.ValueObjects;
using TaxVision.Correspondence.Infrastructure.Persistence;
using TaxVision.Correspondence.Infrastructure.Purge;

namespace TaxVision.Correspondence.Tests.Integration;

/// <summary>PB-07 contra SQL real: el borrado de un cliente borra su correo y no toca el de otro cliente.</summary>
public sealed class CorrespondenceCustomerErasureConsumerTests
{
    private const string ClientAddress = "jane@pb07.test";
    private const string OtherAddress = "john@pb07.test";

    private static readonly TemporaryTestDatabase Database = new(
        "cor_erase",
        () =>
            Environment.GetEnvironmentVariable("CORRESPONDENCE_SQLSERVER_TESTS")
            ?? new ConfigurationBuilder()
                .AddUserSecrets("236deafb-0353-4dac-8aed-b15fbb76ae20")
                .Build()
                .GetConnectionString("Default")
            ?? throw new InvalidOperationException(
                "Set CORRESPONDENCE_SQLSERVER_TESTS or the Api user-secrets to run this test."
            ),
        connection =>
        {
            using var db = NewContext(connection);
            db.Database.EnsureCreated();
        }
    );

    private readonly Guid _tenantId = Guid.NewGuid();
    private readonly Guid _customerId = Guid.NewGuid();
    private readonly Guid _otherCustomerId = Guid.NewGuid();

    [Fact(Timeout = 120_000)]
    public async Task Erasure_deletes_the_customer_mail_and_keeps_the_other_customer()
    {
        var (threadId, emailId) = await SeedMailAsync(_customerId, ClientAddress);
        var (otherThreadId, otherEmailId) = await SeedMailAsync(_otherCustomerId, OtherAddress);
        var draftId = await SeedDraftAsync(_customerId, threadId, ClientAddress);
        var otherDraftId = await SeedDraftAsync(_otherCustomerId, otherThreadId, OtherAddress);
        await SeedUnmatchedAsync(ClientAddress);
        await SeedUnmatchedAsync(OtherAddress);

        var ack = await EraseAsync(attempt: 1);

        Assert.NotNull(ack);
        Assert.Equal("Correspondence", ack.Service);
        Assert.Equal(_customerId, ack.CustomerId);
        Assert.True(ack.DeletedRecords > 0);

        await using var db = NewContext(Database.ConnectionString);
        Assert.False(await db.IncomingEmails.IgnoreQueryFilters().AnyAsync(e => e.Id == emailId));
        Assert.False(await db.IncomingEmailRecipients.IgnoreQueryFilters().AnyAsync(r => r.IncomingEmailId == emailId));
        Assert.False(
            await db.IncomingEmailAttachments.IgnoreQueryFilters().AnyAsync(a => a.IncomingEmailId == emailId)
        );
        Assert.False(await db.EmailThreads.IgnoreQueryFilters().AnyAsync(t => t.Id == threadId));
        Assert.False(await db.Drafts.IgnoreQueryFilters().AnyAsync(d => d.Id == draftId));
        Assert.False(await db.DraftRecipients.IgnoreQueryFilters().AnyAsync(r => r.DraftId == draftId));
        Assert.False(await db.DeliveryNotices.IgnoreQueryFilters().AnyAsync(n => n.DraftId == draftId));
        Assert.False(await db.CustomerEmailAddresses.IgnoreQueryFilters().AnyAsync(a => a.CustomerId == _customerId));
        Assert.False(
            await db
                .UnmatchedIncomingEmails.IgnoreQueryFilters()
                .AnyAsync(u => u.TenantId == _tenantId && u.FromAddress == ClientAddress)
        );

        Assert.True(await db.IncomingEmails.IgnoreQueryFilters().AnyAsync(e => e.Id == otherEmailId));
        Assert.True(await db.EmailThreads.IgnoreQueryFilters().AnyAsync(t => t.Id == otherThreadId));
        Assert.True(await db.Drafts.IgnoreQueryFilters().AnyAsync(d => d.Id == otherDraftId));
        Assert.True(await db.DeliveryNotices.IgnoreQueryFilters().AnyAsync(n => n.DraftId == otherDraftId));
        Assert.True(
            await db.CustomerEmailAddresses.IgnoreQueryFilters().AnyAsync(a => a.CustomerId == _otherCustomerId)
        );
        Assert.True(
            await db
                .UnmatchedIncomingEmails.IgnoreQueryFilters()
                .AnyAsync(u => u.TenantId == _tenantId && u.FromAddress == OtherAddress)
        );
    }

    [Fact(Timeout = 120_000)]
    public async Task A_late_assignment_snapshot_does_not_bring_the_client_back()
    {
        await EraseAsync(attempt: 1);

        await using (var db = NewContext(Database.ConnectionString))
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

        await using var check = NewContext(Database.ConnectionString);
        Assert.False(
            await check
                .Set<CustomerAssignmentProjection>()
                .IgnoreQueryFilters()
                .AnyAsync(a => a.TenantId == _tenantId && a.CustomerId == _customerId && a.UserId != Guid.Empty)
        );
    }

    [Fact(Timeout = 120_000)]
    public async Task Second_request_deletes_nothing_and_acknowledges_again()
    {
        await SeedMailAsync(_customerId, ClientAddress);
        await EraseAsync(attempt: 1);

        var retry = await EraseAsync(attempt: 2);

        Assert.NotNull(retry);
        Assert.Equal(0, retry.DeletedRecords);
        Assert.Equal(0, retry.AnonymizedRecords);
    }

    private static CorrespondenceDbContext NewContext(string connection) =>
        new(new DbContextOptionsBuilder<CorrespondenceDbContext>().UseSqlServer(connection).Options, new NoTenant());

    private async Task<CustomerErasureStepCompletedIntegrationEvent?> EraseAsync(int attempt)
    {
        await using var db = NewContext(Database.ConnectionString);
        await using var tx = await db.Database.BeginTransactionAsync();
        var ack = await CorrespondenceCustomerErasureConsumer.Handle(
            new CustomerErasureRequestedIntegrationEvent
            {
                TenantId = _tenantId,
                CustomerId = _customerId,
                ErasureId = Guid.NewGuid(),
                RequestedByUserId = Guid.NewGuid(),
                RequestedAtUtc = DateTime.UtcNow,
                Attempt = attempt,
            },
            new CorrespondenceCustomerErasureParticipant(db),
            db,
            NullLogger<CustomerErasureRequestedIntegrationEvent>.Instance,
            CancellationToken.None
        );
        await tx.CommitAsync();
        return ack;
    }

    private async Task<(Guid ThreadId, Guid EmailId)> SeedMailAsync(Guid customerId, string address)
    {
        var at = DateTime.UtcNow.AddDays(-1);
        var thread = EmailThread
            .NewFromMessage(_tenantId, customerId, "Your 2025 return", $"pt-{Guid.NewGuid():N}", at)
            .Value;
        var email = IncomingEmail
            .Create(
                _tenantId,
                customerId,
                thread.Id,
                Guid.NewGuid(),
                "gmail",
                $"pm-{Guid.NewGuid():N}",
                EmailAddress.Create(address).Value,
                "Client",
                "Your 2025 return",
                "My SSN is attached",
                at,
                true,
                1,
                recipients:
                [
                    new IncomingEmailRecipientData(
                        EmailAddress.Create("office@pb07.test").Value,
                        EmailRecipientType.To,
                        null
                    ),
                ],
                attachments: [new IncomingEmailAttachmentData("w2.pdf", "application/pdf", 10, "att-1", false)]
            )
            .Value;
        email.AddMailboxCopy(Guid.NewGuid(), $"copy-{Guid.NewGuid():N}");

        await using var db = NewContext(Database.ConnectionString);
        db.EmailThreads.Add(thread);
        db.IncomingEmails.Add(email);
        db.CustomerEmailAddresses.Add(
            CustomerEmailAddress.Create(_tenantId, customerId, EmailAddress.Create(address).Value)
        );
        await db.SaveChangesAsync();
        return (thread.Id, email.Id);
    }

    private async Task<Guid> SeedDraftAsync(Guid customerId, Guid threadId, string address)
    {
        var accountId = Guid.NewGuid();
        var draft = Draft.CreateNew(_tenantId, customerId, accountId, Guid.NewGuid()).Value;
        draft.AutoSave(
            "Your return",
            "<p>Hi, your refund is ready</p>",
            null,
            [new DraftRecipientData(EmailAddress.Create(address).Value, EmailRecipientType.To, "Client")]
        );
        var notice = DeliveryNotice
            .Create(
                _tenantId,
                threadId,
                draft.Id,
                Guid.NewGuid(),
                customerId,
                accountId,
                address,
                DeliveryOutcome.NotDelivered,
                null,
                null,
                null,
                false,
                null,
                null,
                DateTime.UtcNow,
                DateTime.UtcNow
            )
            .Value;

        await using var db = NewContext(Database.ConnectionString);
        db.Drafts.Add(draft);
        db.DeliveryNotices.Add(notice);
        await db.SaveChangesAsync();
        return draft.Id;
    }

    private async Task SeedUnmatchedAsync(string address)
    {
        await using var db = NewContext(Database.ConnectionString);
        db.UnmatchedIncomingEmails.Add(
            UnmatchedIncomingEmail
                .Create(
                    _tenantId,
                    EmailAddress.Create(address).Value,
                    "Question",
                    $"pm-{Guid.NewGuid():N}",
                    DateTime.UtcNow,
                    UnmatchedReason.NoCustomerMatch
                )
                .Value
        );
        await db.SaveChangesAsync();
    }

    private sealed class NoTenant : ITenantContext
    {
        public Guid TenantId => Guid.Empty;
        public bool HasTenant => false;

        public void SetTenant(Guid id) { }
    }
}
