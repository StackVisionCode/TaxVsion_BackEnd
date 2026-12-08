namespace TaxVision.Mobile.Domain.Trips;

/// <summary>
/// Reembolso que paga la oficina por un viaje. No es la deducción: nunca usa la tasa del IRS ni la cambia.
/// </summary>
public sealed record OfficeReimbursement(decimal RatePerMile, string Currency, decimal Amount)
{
    /// <summary>La tarifa guardada en el viaje o, si no tiene, la de la oficina en su fecha. Solo viajes terminados.</summary>
    public static OfficeReimbursement? For(
        TripDeductionFacts trip,
        decimal? savedRate,
        string? savedCurrency,
        DateOnly localDate,
        IReadOnlyList<RatePeriod> officeRates
    )
    {
        if (trip.Status != TripStatus.Completed || !TripPurpose.IsDeductible(trip.Purpose))
            return null;
        if (savedRate is { } rate && !string.IsNullOrEmpty(savedCurrency))
            return new(rate, savedCurrency, MileageAmount.For(trip.DistanceMeters, rate));
        var office = officeRates
            .Where(r => r.Purpose == trip.Purpose && r.EffectiveFrom <= localDate)
            .MaxBy(r => r.EffectiveFrom);
        return office is null
            ? null
            : new(office.RatePerMile, office.Currency, MileageAmount.For(trip.DistanceMeters, office.RatePerMile));
    }
}
