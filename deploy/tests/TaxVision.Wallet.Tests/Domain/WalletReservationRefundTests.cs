using TaxVision.Wallet.Domain.Reservations;
using TaxVision.Wallet.Tests.TestDoubles;

namespace TaxVision.Wallet.Tests.Domain;

// PW-18 (D-39): un SMS cobrado que el proveedor no entregó vuelve al saldo, sin pasar nunca de lo cobrado.
public sealed class WalletReservationRefundTests
{
    [Fact]
    public void Refunds_one_charged_unit_at_the_price_it_was_charged()
    {
        var reservation = Settled(reservedMicros: 30_000, reservedUnits: 3, consumedUnits: 3);

        var refund = reservation.RefundUnits(1, Later);

        Assert.True(refund.IsSuccess);
        Assert.Equal(10_000, refund.Value);
        Assert.Equal(1, reservation.RefundedUnits);
        Assert.Equal(10_000, reservation.RefundedMicros);
    }

    [Fact]
    public void Never_refunds_more_than_was_charged_and_the_rounding_adds_up()
    {
        var reservation = Settled(reservedMicros: 10_000, reservedUnits: 3, consumedUnits: 3);

        var total = 0L;
        for (var i = 0; i < 3; i++)
            total += reservation.RefundUnits(1, Later).Value;

        Assert.Equal(10_000, total);
        Assert.Equal(ReservationErrors.NothingToRefund, reservation.RefundUnits(1, Later).Error);
    }

    [Fact]
    public void An_open_reservation_cannot_refund_yet()
    {
        var reservation = ReservationBuilder.Open(Guid.NewGuid(), "sms", Guid.NewGuid(), 10_000, 1);

        Assert.Equal(ReservationErrors.NotSettledYet, reservation.RefundUnits(1, Later).Error);
    }

    [Fact]
    public void An_expired_reservation_charged_nothing_so_it_refunds_nothing()
    {
        var reservation = ReservationBuilder.Open(Guid.NewGuid(), "sms", Guid.NewGuid(), 10_000, 1);
        reservation.Expire(DateTime.UtcNow);

        Assert.Equal(ReservationErrors.NothingToRefund, reservation.RefundUnits(1, Later).Error);
    }

    [Fact]
    public void A_unit_lost_before_the_settlement_was_never_charged()
    {
        var reservation = Settled(reservedMicros: 10_000, reservedUnits: 1, consumedUnits: 1);

        Assert.Equal(
            ReservationErrors.NothingToRefund,
            reservation.RefundUnits(1, DateTime.UtcNow.AddMinutes(-5)).Error
        );
    }

    private static DateTime Later => DateTime.UtcNow.AddMinutes(5);

    private static WalletReservation Settled(long reservedMicros, int reservedUnits, int consumedUnits)
    {
        var reservation = ReservationBuilder.Open(Guid.NewGuid(), "sms", Guid.NewGuid(), reservedMicros, reservedUnits);
        var consumed = reservedMicros * consumedUnits / reservedUnits;
        reservation.Settle(Usd(consumed), Usd(reservedMicros - consumed), consumedUnits);
        return reservation;
    }
}
