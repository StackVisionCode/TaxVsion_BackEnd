using BuildingBlocks.Messaging;
using BuildingBlocks.Messaging.PaymentIntegrationEvents;
using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.Wallet.Application.Wallet.Consumers;
using TaxVision.Wallet.Domain.Wallet;
using TaxVision.Wallet.Tests.TestDoubles;
using static TaxVision.Wallet.Tests.TestDoubles.TestMoney;
using WalletAggregate = TaxVision.Wallet.Domain.Wallet.Wallet;

namespace TaxVision.Wallet.Tests.Application;

/// <summary>PW-09: una recarga reembolsada o con contracargo se descuenta del saldo; si queda negativo, se congela.</summary>
public sealed class WalletFundingReversalConsumerTests
{
    private const long FiftyDollars = 50_000_000;

    private readonly Guid _tenantId = Guid.NewGuid();
    private readonly Guid _paymentId = Guid.NewGuid();
    private readonly Guid _topUpId = Guid.NewGuid();
    private readonly FakeWalletRepository _wallets = new();
    private readonly FakeUnitOfWork _unitOfWork = new();

    [Fact]
    public async Task A_refunded_top_up_is_taken_out_of_the_balance()
    {
        var wallet = SeedFunded();

        await RefundAsync(cumulativeCents: 2_000);

        Assert.Equal(30_000_000, wallet.PostedMicros);
        Assert.Equal(WalletStatus.Active, wallet.Status);
    }

    [Fact]
    public async Task A_redelivered_or_out_of_order_refund_is_taken_only_once()
    {
        var wallet = SeedFunded();

        await RefundAsync(cumulativeCents: 3_000);
        await RefundAsync(cumulativeCents: 3_000);
        await RefundAsync(cumulativeCents: 1_000);

        Assert.Equal(20_000_000, wallet.PostedMicros);
    }

    [Fact]
    public async Task A_refund_never_takes_more_than_was_credited()
    {
        var wallet = SeedFunded();

        await RefundAsync(cumulativeCents: 90_000);

        Assert.Equal(0, wallet.PostedMicros);
        Assert.Equal(WalletStatus.Active, wallet.Status);
    }

    [Fact]
    public async Task A_negative_balance_freezes_the_wallet()
    {
        var wallet = SeedFunded();
        Spend(wallet, 40_000_000);

        await RefundAsync(cumulativeCents: 5_000);

        Assert.Equal(-40_000_000, wallet.PostedMicros);
        Assert.Equal(WalletStatus.Frozen, wallet.Status);
        Assert.True(wallet.Reserve(Usd(1), "reserve:later").IsFailure);
    }

    [Fact]
    public async Task Paying_the_debt_back_unfreezes_the_wallet()
    {
        var wallet = SeedFunded();
        Spend(wallet, 40_000_000);
        await RefundAsync(cumulativeCents: 5_000);

        wallet.Credit(Usd(40_000_000), "topup:debt");

        Assert.Equal(0, wallet.AvailableMicros);
        Assert.Equal(WalletStatus.Active, wallet.Status);
    }

    [Fact]
    public async Task An_open_dispute_takes_the_whole_top_up_and_winning_it_gives_it_back()
    {
        var wallet = SeedFunded();

        await DisputeAsync("opened", 1);
        Assert.Equal(0, wallet.PostedMicros);

        await DisputeAsync("won", 2);
        await DisputeAsync("won", 2);
        Assert.Equal(FiftyDollars, wallet.PostedMicros);
    }

    [Fact]
    public async Task A_lost_dispute_does_not_take_the_money_twice()
    {
        var wallet = SeedFunded();

        await DisputeAsync("opened", 1);
        await DisputeAsync("lost", 2);

        Assert.Equal(0, wallet.PostedMicros);
    }

    [Fact]
    public async Task A_dispute_opened_that_arrives_after_winning_it_changes_nothing()
    {
        var wallet = SeedFunded();

        await DisputeAsync("won", 2);
        await DisputeAsync("opened", 1);

        Assert.Equal(FiftyDollars, wallet.PostedMicros);
    }

    [Fact]
    public async Task A_payment_that_never_funded_the_wallet_is_ignored()
    {
        var wallet = SeedFunded();

        await RefundAsync(cumulativeCents: 5_000, paymentId: Guid.NewGuid(), aggregateId: Guid.NewGuid());

        Assert.Equal(FiftyDollars, wallet.PostedMicros);
        Assert.Equal(0, _unitOfWork.SaveCount);
    }

    [Fact]
    public async Task A_refund_that_arrives_before_the_credit_waits_for_it()
    {
        var topUp = WalletTopUpBuilder.Pending(_tenantId, 5_000);
        _wallets.TopUps.Add(topUp);

        await Assert.ThrowsAsync<DependencyNotReadyException>(() =>
            RefundAsync(cumulativeCents: 5_000, aggregateId: topUp.Id)
        );
    }

    private WalletAggregate SeedFunded()
    {
        var wallet = WalletAggregate.Create(_tenantId).Value;
        wallet.Credit(Usd(FiftyDollars), $"topup:{_topUpId:N}", _topUpId, WalletTopUp.ReferenceType);
        _wallets.Wallets.Add(wallet);
        _wallets.FundingCredits.Add(FundingCredit.Create(_tenantId, "PaymentApp", _paymentId, FiftyDollars));
        return wallet;
    }

    private static void Spend(WalletAggregate wallet, long micros)
    {
        wallet.Reserve(Usd(micros), "reserve:spent");
        wallet.Consume(Usd(micros), "consume:spent");
    }

    private Task RefundAsync(long cumulativeCents, Guid? paymentId = null, Guid? aggregateId = null) =>
        WalletFundingReversalConsumer.Handle(
            new PaymentRefundedIntegrationEvent
            {
                TenantId = _tenantId,
                AggregateId = aggregateId ?? _topUpId,
                AggregateVersion = 1,
                PaymentSource = "PaymentApp",
                PaymentId = paymentId ?? _paymentId,
                GrossAmountCents = 5_000,
                DiscountAmountCents = 0,
                NetAmountCents = 5_000,
                Currency = "USD",
                RefundReference = $"{_paymentId:N}:{cumulativeCents}",
                RefundDeltaAmountCents = cumulativeCents,
                CumulativeRefundedAmountCents = cumulativeCents,
                RefundedAtUtc = DateTime.UtcNow,
            },
            _wallets,
            _unitOfWork,
            new FakeCorrelationContext(),
            NullLogger<FundingCredit>.Instance,
            CancellationToken.None
        );

    private Task DisputeAsync(string status, long version) =>
        WalletFundingReversalConsumer.Handle(
            new PaymentChargebackChangedIntegrationEvent
            {
                TenantId = _tenantId,
                AggregateId = _topUpId,
                AggregateVersion = 1,
                PaymentSource = "PaymentApp",
                PaymentId = _paymentId,
                GrossAmountCents = 5_000,
                DiscountAmountCents = 0,
                NetAmountCents = 5_000,
                Currency = "USD",
                DisputeId = $"chargeback:{_paymentId:N}",
                DisputeStatus = status,
                DisputeVersion = version,
                DisputedAmountCents = 5_000,
                ChangedAtUtc = DateTime.UtcNow,
            },
            _wallets,
            _unitOfWork,
            new FakeCorrelationContext(),
            NullLogger<FundingCredit>.Instance,
            CancellationToken.None
        );
}
