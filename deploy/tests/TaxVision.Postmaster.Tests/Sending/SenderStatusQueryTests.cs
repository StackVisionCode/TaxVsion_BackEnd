using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using TaxVision.Postmaster.Application.Sending.Queries.GetSenderStatus;
using TaxVision.Postmaster.Domain.Projections;
using TaxVision.Postmaster.Domain.Sending;
using TaxVision.Postmaster.Infrastructure.Persistence;
using TaxVision.Postmaster.Infrastructure.Persistence.Repositories;
using TaxVision.Postmaster.Tests.Consumers;
using TaxVision.Postmaster.Tests.Providers;

namespace TaxVision.Postmaster.Tests.Sending;

/// <summary>Tarjeta «Sending» del CRM: derecho, buzón de envío y recuento por motivo, solo de la oficina del token.</summary>
public sealed class SenderStatusQueryTests
{
    private static readonly Guid Office = Guid.NewGuid();
    private static readonly Guid OtherOffice = Guid.NewGuid();
    private static readonly DateTime Now = new(2026, 11, 30, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task Reports_module_default_mailbox_and_reasons_for_the_callers_office_only()
    {
        await using var db = CreateContext();
        await AddAsync(db, Office, SenderDecisionReason.OfficeMailbox);
        await AddAsync(db, Office, SenderDecisionReason.OfficeMailbox);
        await AddAsync(db, Office, SenderDecisionReason.NoMailbox);
        await AddAsync(db, OtherOffice, SenderDecisionReason.NoMailbox);
        var mailboxes = new FakeConnectedMailboxRepository();
        var chosen = ConnectedMailbox.ForNewConnection(Office, Guid.NewGuid(), "gmail", "billing@office.example", Now);
        chosen.SetDefaultSender(true);
        await mailboxes.AddAsync(chosen);
        await mailboxes.AddAsync(
            ConnectedMailbox.ForNewConnection(Office, Guid.NewGuid(), "gmail", "front@office.example", Now)
        );

        var status = await GetSenderStatusHandler.Handle(
            new GetSenderStatusQuery(Office, Now),
            mailboxes,
            new FakeModulesReader { Default = ["email"] },
            new SentMessageRepository(db),
            CancellationToken.None
        );

        Assert.True(status.HasEmailModule);
        Assert.Equal("billing@office.example", status.DefaultMailbox!.Address);
        Assert.False(status.NeedsChoice);
        Assert.Equal(2, status.OfficeMailboxes.Count);
        Assert.Equal(2, status.Last30Days[SenderDecisionReason.OfficeMailbox]);
        Assert.Equal(1, status.Last30Days[SenderDecisionReason.NoMailbox]);
    }

    [Fact]
    public async Task Several_office_mailboxes_without_a_choice_need_one()
    {
        await using var db = CreateContext();
        var mailboxes = new FakeConnectedMailboxRepository();
        await mailboxes.AddAsync(
            ConnectedMailbox.ForNewConnection(Office, Guid.NewGuid(), "gmail", "a@o.example", Now)
        );
        await mailboxes.AddAsync(
            ConnectedMailbox.ForNewConnection(Office, Guid.NewGuid(), "gmail", "b@o.example", Now)
        );

        var status = await GetSenderStatusHandler.Handle(
            new GetSenderStatusQuery(Office, Now),
            mailboxes,
            new FakeModulesReader { Default = ["email"] },
            new SentMessageRepository(db),
            CancellationToken.None
        );

        Assert.True(status.NeedsChoice);
        Assert.Null(status.DefaultMailbox);
    }

    private static async Task AddAsync(PostmasterDbContext db, Guid tenantId, string reason)
    {
        var message = SentMessage
            .Queue(
                tenantId,
                Guid.NewGuid().ToString("N"),
                "Hello",
                "no-reply@taxoffix.com",
                EmailStream.Transactional,
                "system-smtp",
                null,
                null,
                null,
                null,
                null,
                Now.AddDays(-1)
            )
            .Value;
        message.RecordSenderDecision(SenderPolicy.OfficePreferred, reason);
        await db.SentMessages.AddAsync(message);
        await db.SaveChangesAsync();
    }

    private static PostmasterDbContext CreateContext() =>
        new(
            new DbContextOptionsBuilder<PostmasterDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options,
            new NoTenantContext()
        );

    private sealed class NoTenantContext : ITenantContext
    {
        public Guid TenantId => Guid.Empty;
        public bool HasTenant => false;

        public void SetTenant(Guid tenantId) { }
    }
}
