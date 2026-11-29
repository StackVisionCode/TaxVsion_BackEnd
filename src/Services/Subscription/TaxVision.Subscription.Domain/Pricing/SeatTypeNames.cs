using TaxVision.Subscription.Domain.Seats;

namespace TaxVision.Subscription.Domain.Pricing;

/// <summary>Nombre comercial de cada tipo de asiento (en inglés, va al aviso de la oficina). Nunca el nombre del enum.</summary>
public static class SeatTypeNames
{
    public static string Of(SeatType seatType) =>
        seatType switch
        {
            SeatType.Standard => "Standard seat",
            SeatType.Portal => "Portal seat",
            SeatType.Signature => "Signature seat",
            SeatType.ReadOnly => "Read-only seat",
            SeatType.ServiceAccount => "Service account seat",
            _ => "Seat",
        };
}
