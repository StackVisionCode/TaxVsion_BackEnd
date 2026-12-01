using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using TaxVision.Postmaster.Application.Abstractions;
using TaxVision.Postmaster.Application.Sending.Commands.ReconcileUnknownOutcomes;
using TaxVision.Postmaster.Domain.Projections;
using TaxVision.Postmaster.Domain.Providers;
using TaxVision.Postmaster.Domain.Sending;
using TaxVision.Postmaster.Infrastructure.Persistence;
using TaxVision.Postmaster.Infrastructure.Persistence.Repositories;
using TaxVision.Postmaster.Tests.Providers;

namespace TaxVision.Postmaster.Tests.Sending;

/// <summary>
/// SCR-PC: un envío por el buzón con resultado desconocido nunca se reenvía. La reconciliación pregunta a Connectors
/// por su Message-ID: si salió, pasa a enviado; si no, queda «no enviado» para que una persona decida.
/// </summary>
public sealed class UnknownOutcomeReconciliationTests
{
    private static readonly Guid TenantId = Guid.NewGuid();
    private static readonly DateTime Now = new(2026, 11, 30, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task Found_message_is_marked_sent()
    {
        await using var db = CreateContext();
        var (message, mailboxes) = await AddUnknownAsync(db, "gmail");
        var lookup = new FakeLookup(MessageLookupOutcome.Found);

        await RunAsync(db, mailboxes, lookup, max: 10);

        var reloaded = await db.SentMessages.IgnoreQueryFilters().SingleAsync(m => m.Id == message.Id);
        Assert.Equal(SentMessageStatus.Sent, reloaded.Status);
        Assert.Equal(SentMessageActivity.Sent, reloaded.Activity);
        Assert.NotNull(reloaded.ReconciledAtUtc);
    }

    [Fact]
    public async Task Missing_message_is_never_resent()
    {
        await using var db = CreateContext();
        var (message, mailboxes) = await AddUnknownAsync(db, "gmail");
        var lookup = new FakeLookup(MessageLookupOutcome.NotFound);

        await RunAsync(db, mailboxes, lookup, max: 10);

        var reloaded = await db.SentMessages.IgnoreQueryFilters().SingleAsync(m => m.Id == message.Id);
        Assert.Equal(SentMessageStatus.Failed, reloaded.Status);
        Assert.Equal(SentMessageActivity.NotSent, reloaded.Activity);
        // Una segunda vuelta no la vuelve a mirar.
        await RunAsync(db, mailboxes, lookup, max: 10);
        Assert.Equal(1, lookup.Calls);
    }

    [Fact]
    public async Task Unsupported_provider_stays_unconfirmed()
    {
        await using var db = CreateContext();
        var (message, mailboxes) = await AddUnknownAsync(db, "imap");
        var lookup = new FakeLookup(MessageLookupOutcome.Found);

        await RunAsync(db, mailboxes, lookup, max: 10);

        var reloaded = await db.SentMessages.IgnoreQueryFilters().SingleAsync(m => m.Id == message.Id);
        Assert.Equal(SentMessageActivity.Unconfirmed, reloaded.Activity);
        Assert.Equal(0, lookup.Calls);
    }

    [Fact]
    public async Task Reconciliation_is_bounded_per_run()
    {
        await using var db = CreateContext();
        var mailboxes = new FakeConnectedMailboxRepository();
        for (var i = 0; i < 5; i++)
            await AddUnknownAsync(db, "gmail", mailboxes);
        var lookup = new FakeLookup(MessageLookupOutcome.Unavailable);

        await RunAsync(db, mailboxes, lookup, max: 2);

        Assert.Equal(2, lookup.Calls);
    }

    private static Task RunAsync(
        PostmasterDbContext db,
        FakeConnectedMailboxRepository mailboxes,
        FakeLookup lookup,
        int max
    ) =>
        ReconcileUnknownOutcomesHandler.Handle(
            new ReconcileUnknownOutcomesCommand(Now.AddHours(-24), max, Now),
            new SentMessageRepository(db),
            mailboxes,
            lookup,
            db,
            CancellationToken.None
        );

    private static async Task<(SentMessage Message, FakeConnectedMailboxRepository Mailboxes)> AddUnknownAsync(
        PostmasterDbContext db,
        string providerCode,
        FakeConnectedMailboxRepository? mailboxes = null
    )
    {
        mailboxes ??= new FakeConnectedMailboxRepository();
        var address = $"office{Guid.NewGuid():N}@gmail.com";
        await mailboxes.AddAsync(
            ConnectedMailbox.ForNewConnection(TenantId, Guid.NewGuid(), providerCode, address, Now.AddDays(-1))
        );
        var message = SentMessage
            .Queue(
                TenantId,
                Guid.NewGuid().ToString("N"),
                "Documents needed",
                address,
                EmailStream.Transactional,
                providerCode,
                null,
                null,
                "Office",
                null,
                "task.client_request_created.v1",
                Now.AddHours(-1),
                ProviderScope.TenantMailbox,
                deliveryLane: DeliveryLane.TenantMailbox
            )
            .Value;
        message.AddRecipient("client@example.com", RecipientType.To, null);
        message.MarkAsSending();
        message.MarkOutcomeUnknown("mailbox.outcomeUnknown: Connectors did not answer in time.", Now.AddHours(-1));
        await db.SentMessages.AddAsync(message);
        await db.SaveChangesAsync();
        return (message, mailboxes);
    }

    private static PostmasterDbContext CreateContext() =>
        new(
            new DbContextOptionsBuilder<PostmasterDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options,
            new NoTenantContext()
        );

    private sealed class FakeLookup(MessageLookupOutcome outcome) : IConnectorsMessageLookup
    {
        public int Calls { get; private set; }

        public Task<MessageLookupOutcome> LookupAsync(
            Guid tenantId,
            Guid accountId,
            string internetMessageId,
            CancellationToken ct
        )
        {
            Calls++;
            return Task.FromResult(outcome);
        }
    }

    private sealed class NoTenantContext : ITenantContext
    {
        public Guid TenantId => Guid.Empty;
        public bool HasTenant => false;

        public void SetTenant(Guid tenantId) { }
    }
}
