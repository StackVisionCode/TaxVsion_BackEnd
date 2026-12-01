using Microsoft.Extensions.Caching.Memory;
using TaxVision.Connectors.Application.Accounts;
using TaxVision.Connectors.Application.Accounts.QuotaPolicy;
using TaxVision.Connectors.Domain.Accounts;
using TaxVision.Connectors.Infrastructure.Accounts;
using TaxVision.Connectors.Tests.OAuth;

namespace TaxVision.Connectors.Tests.Accounts;

/// <summary>
/// Decisión del dueño (2026-12-01): el tope de buzones se hace cumplir por defecto. Solo impide conectar uno nuevo por
/// encima del cupo; Enterprise (ilimitado) nunca frena.
/// </summary>
public sealed class MailboxQuotaEnforcedByDefaultTests
{
    private static readonly Guid Tenant = Guid.NewGuid();

    private static MailboxCapacityMode DefaultMode => MailboxQuotaPolicy.CreateDefault(DateTime.UtcNow).Mode;

    [Fact]
    public void The_default_mode_is_enforce()
    {
        Assert.Equal(MailboxCapacityMode.Enforce, DefaultMode);
    }

    [Fact]
    public async Task Without_a_stored_policy_the_reader_and_the_startup_announcement_enforce()
    {
        var policies = new InMemoryMailboxQuotaPolicies();
        var reader = new CachedMailboxQuotaModeReader(policies, new MemoryCache(new MemoryCacheOptions()));

        var announced = Assert.Single(await new MailboxQuotaModeSource(policies).CurrentAsync(CancellationToken.None));

        Assert.Equal(MailboxCapacityMode.Enforce, await reader.GetAsync(CancellationToken.None));
        Assert.Equal(
            ("Enforce", new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc)),
            (announced.Mode, announced.ChangedAtUtc)
        );
    }

    [Theory]
    [InlineData(5)]
    [InlineData(2)]
    public async Task Pro_and_starter_cannot_connect_a_mailbox_past_their_limit(long limit)
    {
        var ledger = new FakeMailboxQuotaLedger();
        var capacity = TestMailboxCapacity.Create(ledger, limit, DefaultMode);
        for (var connected = 0; connected < limit; connected++)
            await ConnectAsync(capacity, Guid.NewGuid());

        var refused = await capacity.ReserveAsync(Tenant, Guid.NewGuid(), CancellationToken.None);

        Assert.Equal(MailboxCapacity.LimitReachedCode, refused.Error.Code);
        Assert.Equal(limit, ledger.UsedOf(Tenant));
    }

    [Fact]
    public async Task Enterprise_without_a_limit_never_stops()
    {
        var ledger = new FakeMailboxQuotaLedger();
        var capacity = TestMailboxCapacity.Create(ledger, limit: null, DefaultMode);

        for (var connected = 0; connected < 30; connected++)
            await ConnectAsync(capacity, Guid.NewGuid());

        Assert.Equal(30, ledger.UsedOf(Tenant));
    }

    private static async Task ConnectAsync(MailboxCapacity capacity, Guid accountId)
    {
        var unit = await capacity.ReserveAsync(Tenant, accountId, CancellationToken.None);
        Assert.True(unit.IsSuccess);
        await capacity.ConfirmAsync(unit.Value, new FakeMessageBus(), CancellationToken.None);
    }
}
