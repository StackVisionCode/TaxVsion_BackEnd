using BuildingBlocks.Messaging.WalletIntegrationEvents;
using BuildingBlocks.Results;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.Wallet.Application.Wallet.Credits;
using TaxVision.Wallet.Domain.ValueObjects;
using TaxVision.Wallet.Domain.Wallet;
using TaxVision.Wallet.Infrastructure.Persistence.Repositories;
using WalletAggregate = TaxVision.Wallet.Domain.Wallet.Wallet;

namespace TaxVision.Wallet.Tests.Integration;

/// <summary>D-90: la reversa de un premio baja solo el saldo de premios; lo recargado por la oficina no se toca.</summary>
public sealed class RewardReversalIntegrationTests : IAsyncLifetime
{
    private const long Reward = 9_900_000;
    private const long TopUp = 50_000_000;

    private readonly Guid _tenantId = Guid.NewGuid();
    private readonly Guid _referenceId = Guid.NewGuid();

    public async Task InitializeAsync()
    {
        Assert.True((await SendAsync(reverse: false)).Succeeded);
        await ChangeWalletAsync(wallet => wallet.Credit(Usd(TopUp), "topup:own-money"));
    }

    public async Task DisposeAsync()
    {
        await using var db = WalletTestDatabase.NewContext(_tenantId);
        await db.LedgerEntries.IgnoreQueryFilters().Where(e => e.TenantId == _tenantId).ExecuteDeleteAsync();
        await db.Wallets.IgnoreQueryFilters().Where(w => w.TenantId == _tenantId).ExecuteDeleteAsync();
    }

    [Fact]
    public async Task Takes_only_the_reward_and_keeps_the_topped_up_money()
    {
        var first = await SendAsync(reverse: true);
        var retry = await SendAsync(reverse: true);

        Assert.True(first.Succeeded);
        Assert.True(retry.Succeeded);
        Assert.True(retry.WasReplay);
        Assert.Equal((TopUp, 0L), await BalancesAsync());
    }

    [Fact]
    public async Task A_spent_reward_is_not_taken_from_the_topped_up_money()
    {
        await ChangeWalletAsync(wallet => wallet.Reserve(Usd(Reward), "reserve:campaign"));
        await ChangeWalletAsync(wallet => wallet.Consume(Usd(Reward), "consume:campaign"));

        var result = await SendAsync(reverse: true);

        Assert.False(result.Succeeded);
        Assert.Equal("Wallet.InsufficientRewardBalance", result.ErrorCode);
        Assert.Equal((TopUp, 0L), await BalancesAsync());
    }

    private static WalletMoney Usd(long micros) => WalletMoney.Create(micros, "USD").Value;

    private async Task<WalletCreditAppliedIntegrationEvent> SendAsync(bool reverse)
    {
        await using var db = WalletTestDatabase.NewContext(_tenantId);
        return await WalletCreditRequestedConsumer.Handle(
            new WalletCreditRequestedIntegrationEvent
            {
                TenantId = _tenantId,
                CorrelationId = Guid.NewGuid().ToString(),
                ReferenceType = "referral-reward",
                ReferenceId = _referenceId,
                AmountMicros = Reward,
                Currency = "USD",
                Reverse = reverse,
            },
            new WalletRepository(db),
            db,
            NullLogger<CreditWalletCommand>.Instance,
            NullLogger<ReverseWalletCreditCommand>.Instance,
            CancellationToken.None
        );
    }

    private async Task ChangeWalletAsync(Func<WalletAggregate, Result<LedgerEntry>> change)
    {
        await using var db = WalletTestDatabase.NewContext(_tenantId);
        var entry = change(await db.Wallets.SingleAsync());
        Assert.True(entry.IsSuccess);
        db.LedgerEntries.Add(entry.Value);
        await db.SaveChangesAsync();
    }

    private async Task<(long Posted, long Reward)> BalancesAsync()
    {
        await using var db = WalletTestDatabase.NewContext(_tenantId);
        var wallet = await db.Wallets.AsNoTracking().SingleAsync();
        return (wallet.PostedMicros, wallet.RewardMicros);
    }
}
