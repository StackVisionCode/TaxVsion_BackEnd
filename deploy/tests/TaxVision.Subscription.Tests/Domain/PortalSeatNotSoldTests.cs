using TaxVision.Subscription.Domain.Seats;

namespace TaxVision.Subscription.Tests.Domain;

/// <summary>
/// Inv. 08 F5 (D7): el asiento de portal no se vende. El acceso de clientes lo limita
/// <c>clients.max_portal_accounts</c>, no un asiento pagado que nadie cuenta.
/// </summary>
public sealed class PortalSeatNotSoldTests
{
    [Theory]
    [InlineData("Portal")]
    [InlineData("portal")]
    public void A_portal_seat_cannot_be_bought(string seatType)
    {
        var parsed = SeatPurchasePolicy.ParseRequest(1, seatType);

        Assert.Equal("Seat.TypeNotSold", parsed.Error.Code);
    }

    [Fact]
    public void A_staff_seat_is_still_sold()
    {
        Assert.Equal(SeatType.Standard, SeatPurchasePolicy.ParseRequest(1, "Standard").Value);
        Assert.True(SeatPurchasePolicy.EnsureSold(SeatType.Standard).IsSuccess);
        Assert.Equal("Seat.TypeNotSold", SeatPurchasePolicy.EnsureSold(SeatType.Portal).Error.Code);
    }
}
