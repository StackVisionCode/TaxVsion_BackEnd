using TaxVision.Wallet.Domain.ValueObjects;
using TaxVision.Wallet.Domain.Wallet;
using TaxVision.Wallet.Domain.Wallet.Events;
using WalletAggregate = TaxVision.Wallet.Domain.Wallet.Wallet;

namespace TaxVision.Wallet.Tests.Domain;

public sealed class WalletTests
{
    [Fact]
    public void Create_NewWallet_HasZeroBalances()
    {
        var result = WalletAggregate.Create(Guid.NewGuid());

        Assert.True(result.IsSuccess);
        Assert.Equal(0, result.Value.PostedMicros);
        Assert.Equal(0, result.Value.HeldMicros);
        Assert.Equal("USD", result.Value.Currency);
        Assert.Equal(WalletStatus.Active, result.Value.Status);
    }

    [Fact]
    public void Movements_InAnotherCurrency_AreRejectedWithoutTouchingTheBalance()
    {
        var wallet = WalletAggregate.Create(Guid.NewGuid()).Value;
        wallet.Credit(Usd(1_000), "topup:seed");
        wallet.Reserve(Usd(500), "reserve:seed");
        var mxn = WalletMoney.Create(100, "MXN").Value;

        Assert.Equal(WalletErrors.CurrencyMismatch, wallet.Credit(mxn, "a").Error);
        Assert.Equal(WalletErrors.CurrencyMismatch, wallet.Reserve(mxn, "b").Error);
        Assert.Equal(WalletErrors.CurrencyMismatch, wallet.Consume(mxn, "c").Error);
        Assert.Equal(WalletErrors.CurrencyMismatch, wallet.Release(mxn, "d").Error);
        Assert.Equal(WalletErrors.CurrencyMismatch, wallet.Refund(mxn, "e").Error);
        Assert.Equal(WalletErrors.CurrencyMismatch, wallet.Adjust(mxn, "f").Error);
        Assert.Equal(WalletErrors.CurrencyMismatch, wallet.EnsureHoldCovers(mxn).Error);
        Assert.Equal(1_000, wallet.PostedMicros);
        Assert.Equal(500, wallet.HeldMicros);
    }

    [Fact]
    public void EnsureHoldCovers_MoreThanHeld_ReturnsInsufficientHold()
    {
        var wallet = WalletAggregate.Create(Guid.NewGuid()).Value;
        wallet.Credit(Usd(1_000), "topup:seed");
        wallet.Reserve(Usd(500), "reserve:seed");

        Assert.True(wallet.EnsureHoldCovers(Usd(500)).IsSuccess);
        Assert.Equal(WalletErrors.InsufficientHold, wallet.EnsureHoldCovers(Usd(501)).Error);
    }

    [Fact]
    public void Freeze_twice_returns_error()
    {
        var wallet = WalletAggregate.Create(Guid.NewGuid()).Value;

        Assert.True(wallet.Freeze().IsSuccess);
        Assert.Equal(WalletErrors.AlreadyFrozen, wallet.Freeze().Error);
        Assert.Equal(WalletStatus.Frozen, wallet.Status);
    }

    [Fact]
    public void Unfreeze_an_active_wallet_returns_error()
    {
        var wallet = WalletAggregate.Create(Guid.NewGuid()).Value;

        Assert.Equal(WalletErrors.NotFrozen, wallet.Unfreeze().Error);
        wallet.Freeze();
        Assert.True(wallet.Unfreeze().IsSuccess);
        Assert.Equal(WalletStatus.Active, wallet.Status);
    }

    [Fact]
    public void Adjust_debit_never_leaves_available_below_zero()
    {
        var wallet = WalletAggregate.Create(Guid.NewGuid()).Value;
        wallet.Credit(Usd(1_000), "topup:seed");
        wallet.Reserve(Usd(400), "reserve:seed");

        Assert.Equal(WalletErrors.InsufficientFunds, wallet.Adjust(Usd(-601), "adj-1").Error);
        var debited = wallet.Adjust(Usd(-600), "adj-2");

        Assert.True(debited.IsSuccess);
        Assert.Equal(MovementType.Adjustment, debited.Value.Movement);
        Assert.Equal(0, wallet.AvailableMicros);
        Assert.Equal(400, wallet.PostedMicros);
    }

    [Fact]
    public void A_reversed_top_up_that_leaves_debt_announces_the_freeze_once()
    {
        var wallet = SpentWallet();

        wallet.ReverseFunding(Usd(600), "refund-1");
        wallet.ReverseFunding(Usd(400), "refund-2");

        var frozen = Assert.Single(wallet.DomainEvents.OfType<WalletFrozenForNegativeBalanceDomainEvent>());
        Assert.Equal(600, frozen.ShortfallMicros);
        Assert.True(wallet.FrozenForNegativeBalance);
        Assert.Equal(1_000, wallet.ShortfallMicros);
    }

    [Fact]
    public void A_wallet_in_debt_cannot_be_unfrozen_but_can_be_adjusted_back()
    {
        var wallet = SpentWallet();
        wallet.ReverseFunding(Usd(1_000), "refund-1");

        Assert.Equal(WalletErrors.NegativeBalance, wallet.Unfreeze().Error);
        Assert.True(wallet.Adjust(Usd(400), "adj-1").IsSuccess);
        Assert.Equal(WalletStatus.Frozen, wallet.Status);
        Assert.True(wallet.Adjust(Usd(600), "adj-2").IsSuccess);
        Assert.Equal(WalletStatus.Active, wallet.Status);
    }

    [Fact]
    public void A_wallet_frozen_by_an_operator_stays_frozen_after_paying_the_debt()
    {
        var wallet = SpentWallet();
        wallet.ReverseFunding(Usd(1_000), "refund-1");

        Assert.True(wallet.Freeze().IsSuccess);
        wallet.Credit(Usd(1_000), "topup:debt");

        Assert.Equal(WalletStatus.Frozen, wallet.Status);
        Assert.True(wallet.Unfreeze().IsSuccess);
    }

    [Fact]
    public void Spending_uses_the_reward_first()
    {
        var wallet = WalletAggregate.Create(Guid.NewGuid()).Value;
        wallet.Credit(Usd(1_000), "topup:seed");
        wallet.CreditReward(Usd(500), "reward:seed");
        wallet.Reserve(Usd(300), "reserve:seed");
        wallet.Consume(Usd(300), "consume:seed");

        Assert.Equal(200, wallet.RewardMicros);
        Assert.Equal(WalletErrors.InsufficientRewardBalance, wallet.ReverseReward(Usd(500), "reverse").Error);
    }

    private static WalletAggregate SpentWallet()
    {
        var wallet = WalletAggregate.Create(Guid.NewGuid()).Value;
        wallet.Credit(Usd(1_000), "topup:seed");
        wallet.Reserve(Usd(1_000), "reserve:seed");
        wallet.Consume(Usd(1_000), "consume:seed");
        return wallet;
    }
}
