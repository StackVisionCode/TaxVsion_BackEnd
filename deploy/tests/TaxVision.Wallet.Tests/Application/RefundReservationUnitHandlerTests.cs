using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.Wallet.Application.Reservations.Commands;
using TaxVision.Wallet.Domain.Reservations;
using TaxVision.Wallet.Domain.Wallet;
using TaxVision.Wallet.Tests.TestDoubles;
using WalletAggregate = TaxVision.Wallet.Domain.Wallet.Wallet;

namespace TaxVision.Wallet.Tests.Application;

// PW-18 (D-39): el SMS que se cobró y no se entregó vuelve al saldo una sola vez.
public sealed class RefundReservationUnitHandlerTests
{
    private static readonly Guid TenantId = Guid.NewGuid();
    private static readonly Guid BatchId = Guid.NewGuid();

    [Fact]
    public async Task Credits_the_charged_price_back_once_per_message()
    {
        var (wallets, reservations) = SettledSmsBatch();
        var messageId = Guid.NewGuid();
        var postedBefore = wallets.Wallets.Single().PostedMicros;

        var first = await RefundAsync(wallets, reservations, messageId);
        var again = await RefundAsync(wallets, reservations, messageId);

        Assert.True(first.IsSuccess);
        Assert.True(again.IsSuccess);
        Assert.Equal(postedBefore + 10_000, wallets.Wallets.Single().PostedMicros);
        var refund = Assert.Single(wallets.LedgerEntries, e => e.Movement == MovementType.UsageRefund);
        Assert.Equal(10_000, refund.DeltaPostedMicros);
    }

    [Fact]
    public async Task Before_the_batch_is_settled_it_asks_to_try_later_without_touching_the_balance()
    {
        var wallets = new FakeWalletRepository();
        var wallet = WalletAggregate.Create(TenantId).Value;
        wallet.Credit(Usd(1_000_000), "topup:seed");
        wallets.Wallets.Add(wallet);
        var reservations = new FakeReservationRepository();
        reservations.Reservations.Add(ReservationBuilder.Open(TenantId, "individual_sms", BatchId, 20_000, 2));

        var result = await RefundAsync(wallets, reservations, Guid.NewGuid());

        Assert.Equal(ReservationErrors.NotSettledYet, result.Error);
        Assert.Equal(1_000_000, wallet.PostedMicros);
        Assert.Empty(wallets.LedgerEntries);
    }

    private static Task<BuildingBlocks.Results.Result> RefundAsync(
        FakeWalletRepository wallets,
        FakeReservationRepository reservations,
        Guid messageId
    ) =>
        RefundReservationUnitHandler.Handle(
            new RefundReservationUnitCommand(
                TenantId,
                "individual_sms",
                BatchId,
                messageId,
                DateTime.UtcNow.AddMinutes(5)
            ),
            reservations,
            wallets,
            new FakeUnitOfWork(),
            NullLogger<WalletReservation>.Instance,
            CancellationToken.None
        );

    private static (FakeWalletRepository, FakeReservationRepository) SettledSmsBatch()
    {
        var wallets = new FakeWalletRepository();
        var wallet = WalletAggregate.Create(TenantId).Value;
        wallet.Credit(Usd(1_000_000), "topup:seed");
        wallets.Wallets.Add(wallet);
        var reservation = ReservationBuilder.Open(TenantId, "individual_sms", BatchId, 20_000, 2);
        reservation.Settle(Usd(20_000), Usd(0), 2);
        var reservations = new FakeReservationRepository();
        reservations.Reservations.Add(reservation);
        return (wallets, reservations);
    }
}
