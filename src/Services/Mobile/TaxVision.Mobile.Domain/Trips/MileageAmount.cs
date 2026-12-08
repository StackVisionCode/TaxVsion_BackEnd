namespace TaxVision.Mobile.Domain.Trips;

/// <summary>Único cálculo de dinero por millas: distancia sin redondear y resultado a centavos.</summary>
public static class MileageAmount
{
    public const double MetersPerMile = 1609.344;

    public static decimal For(double distanceMeters, decimal ratePerMile) =>
        decimal.Round((decimal)(distanceMeters / MetersPerMile) * ratePerMile, 2, MidpointRounding.AwayFromZero);
}
