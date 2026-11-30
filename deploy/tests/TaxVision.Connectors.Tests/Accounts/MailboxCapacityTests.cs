using BuildingBlocks.Messaging.SubscriptionIntegrationEvents;
using BuildingBlocks.Quotas;
using TaxVision.Connectors.Application.Accounts;
using TaxVision.Connectors.Domain.Accounts;
using TaxVision.Connectors.Domain.Shared;
using TaxVision.Connectors.Tests.OAuth;

namespace TaxVision.Connectors.Tests.Accounts;

/// <summary>COM-011: cuántos buzones puede conectar una oficina, contado con el libro en la base de Connectors.</summary>
public sealed class MailboxCapacityTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly DateTime Now = new(2026, 11, 29, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task Unlimited_counts_every_new_mailbox()
    {
        var ledger = new FakeMailboxQuotaLedger();
        var capacity = TestMailboxCapacity.Create(ledger, limit: null, MailboxCapacityMode.Enforce);

        await ConnectAsync(capacity, Guid.NewGuid());
        await ConnectAsync(capacity, Guid.NewGuid());

        Assert.Equal(2, ledger.UsedOf(Tenant));
    }

    [Fact]
    public async Task At_the_limit_in_enforce_mode_a_new_mailbox_is_refused_with_its_limit()
    {
        var ledger = new FakeMailboxQuotaLedger();
        var capacity = TestMailboxCapacity.Create(ledger, limit: 1, MailboxCapacityMode.Enforce);
        await ConnectAsync(capacity, Guid.NewGuid());

        var second = await capacity.ReserveAsync(Tenant, Guid.NewGuid(), CancellationToken.None);

        Assert.True(second.IsFailure);
        Assert.Equal(MailboxCapacity.LimitReachedCode, second.Error.Code);
        Assert.Equal("Mailbox.Limit.Reached", second.Error.Code);
        Assert.Equal(1L, Convert.ToInt64(second.Error.Params!["limit"]));
        Assert.Equal(1, ledger.UsedOf(Tenant));
        Assert.Equal(0, ledger.ReservedOf(Tenant));
    }

    [Fact]
    public async Task Measure_mode_counts_past_the_limit_and_never_refuses()
    {
        var ledger = new FakeMailboxQuotaLedger();
        var capacity = TestMailboxCapacity.Create(ledger, limit: 1, MailboxCapacityMode.Measure);

        await ConnectAsync(capacity, Guid.NewGuid());
        await ConnectAsync(capacity, Guid.NewGuid());

        Assert.Equal(2, ledger.UsedOf(Tenant));
    }

    [Fact]
    public async Task Off_mode_never_touches_the_ledger()
    {
        var ledger = new FakeMailboxQuotaLedger();
        var capacity = TestMailboxCapacity.Create(ledger, limit: 0, MailboxCapacityMode.Off);

        var unit = await capacity.ReserveAsync(Tenant, Guid.NewGuid(), CancellationToken.None);
        await capacity.ReleaseAsync(Tenant, Guid.NewGuid(), new FakeMessageBus(), CancellationToken.None);

        Assert.True(unit.IsSuccess);
        Assert.Null(unit.Value);
        Assert.Equal(0, ledger.Calls);
    }

    [Fact]
    public async Task Reauthorizing_a_mailbox_that_holds_its_unit_does_not_consume_even_at_the_limit()
    {
        var ledger = new FakeMailboxQuotaLedger();
        var capacity = TestMailboxCapacity.Create(ledger, limit: 1, MailboxCapacityMode.Enforce);
        var account = Guid.NewGuid();
        await ConnectAsync(capacity, account);

        var again = await capacity.ReserveAsync(Tenant, account, CancellationToken.None);

        Assert.True(again.IsSuccess);
        Assert.Null(again.Value);
        Assert.Equal(1, ledger.UsedOf(Tenant));
    }

    [Fact]
    public async Task Disconnecting_releases_the_unit_and_reconnecting_consumes_again()
    {
        var ledger = new FakeMailboxQuotaLedger();
        var capacity = TestMailboxCapacity.Create(ledger, limit: 1, MailboxCapacityMode.Enforce);
        var account = Guid.NewGuid();
        await ConnectAsync(capacity, account);

        await capacity.ReleaseAsync(Tenant, account, new FakeMessageBus(), CancellationToken.None);
        Assert.Equal(0, ledger.UsedOf(Tenant));

        await ConnectAsync(capacity, account);
        Assert.Equal(1, ledger.UsedOf(Tenant));
        var other = await capacity.ReserveAsync(Tenant, Guid.NewGuid(), CancellationToken.None);
        Assert.True(other.IsFailure);
    }

    [Fact]
    public async Task Cancelling_a_reservation_frees_it_without_consuming()
    {
        var ledger = new FakeMailboxQuotaLedger();
        var capacity = TestMailboxCapacity.Create(ledger, limit: 1, MailboxCapacityMode.Enforce);

        var unit = await capacity.ReserveAsync(Tenant, Guid.NewGuid(), CancellationToken.None);
        await capacity.CancelAsync(unit.Value, CancellationToken.None);

        Assert.Equal(0, ledger.UsedOf(Tenant));
        Assert.Equal(0, ledger.ReservedOf(Tenant));
    }

    [Fact]
    public async Task Confirming_and_releasing_publish_the_usage_summary()
    {
        var capacity = TestMailboxCapacity.Create(limit: null, mode: MailboxCapacityMode.Measure);
        var bus = new FakeMessageBus();
        var account = Guid.NewGuid();

        var unit = await capacity.ReserveAsync(Tenant, account, CancellationToken.None);
        await capacity.ConfirmAsync(unit.Value, bus, CancellationToken.None);
        await capacity.ReleaseAsync(Tenant, account, bus, CancellationToken.None);

        var summaries = bus.Published.OfType<TenantUsageSummaryChangedIntegrationEvent>().ToList();
        Assert.Equal(2, summaries.Count);
        Assert.All(summaries, s => Assert.Equal("email.max_connected_mailboxes", s.Key));
        Assert.All(summaries, s => Assert.Equal(UsagePeriod.OngoingKey, s.PeriodKey));
        Assert.Equal(1, summaries[0].Used);
        Assert.Equal(0, summaries[1].Used);
        Assert.True(summaries[1].Sequence > summaries[0].Sequence);
    }

    [Fact]
    public void Over_limit_marks_the_most_recently_connected_and_ignores_disconnected()
    {
        var first = Connected("a@x.com", Now.AddDays(-3));
        var second = Connected("b@x.com", Now.AddDays(-2));
        var third = Connected("c@x.com", Now.AddDays(-1));
        var gone = Connected("d@x.com", Now.AddDays(-4));
        gone.Disconnect(Now);

        var over = MailboxCapacity.OverLimitIds([third, gone, first, second], limit: 2);

        Assert.Equal([third.Id], over);
        Assert.Empty(MailboxCapacity.OverLimitIds([first, second, third], limit: null));
    }

    [Fact]
    public async Task The_capacity_follows_the_policy_mode_without_a_new_deploy()
    {
        var ledger = new FakeMailboxQuotaLedger();
        var modes = new FixedMailboxQuotaMode(MailboxCapacityMode.Measure);
        var capacity = TestMailboxCapacity.Create(ledger, limit: 1, modes: modes);
        await ConnectAsync(capacity, Guid.NewGuid());
        await ConnectAsync(capacity, Guid.NewGuid());

        modes.Value = MailboxCapacityMode.Enforce;
        var third = await capacity.ReserveAsync(Tenant, Guid.NewGuid(), CancellationToken.None);

        Assert.Equal(MailboxCapacity.LimitReachedCode, third.Error.Code);
    }

    private static async Task ConnectAsync(MailboxCapacity capacity, Guid accountId)
    {
        var unit = await capacity.ReserveAsync(Tenant, accountId, CancellationToken.None);
        Assert.True(unit.IsSuccess);
        await capacity.ConfirmAsync(unit.Value, new FakeMessageBus(), CancellationToken.None);
    }

    private static TenantEmailAccount Connected(string email, DateTime at)
    {
        var account = TenantEmailAccount.Create(Tenant, email, ProviderCode.Gmail, Guid.NewGuid(), at).Value;
        account.MarkConnected(at);
        account.Activate(at);
        return account;
    }
}
