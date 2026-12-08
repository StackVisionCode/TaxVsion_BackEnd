namespace TaxVision.Mobile.Domain.Trips;

/// <summary>
/// Única regla de la deducción estimada (app, CRM y exportación): propósito y fecha local de la oficina en que empezó
/// el viaje. Una tasa rige hasta la siguiente y nunca pasa del 31 de diciembre: el IRS publica las de cada año.
/// </summary>
public sealed class StandardRateBook(IReadOnlyList<StandardMileageRate> versions, TimeZoneInfo zone)
{
    /// <summary>Para viajes sin terminar: su respuesta no necesita tasas.</summary>
    public static readonly StandardRateBook Empty = new([], TimeZoneInfo.Utc);

    public TimeZoneInfo Zone { get; } = zone;

    public IReadOnlyList<StandardMileageRate> Versions { get; } = versions;

    public DateOnly LocalDate(DateTime utc) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), Zone));

    public StandardMileageRate? InForce(string purpose, DateOnly date) =>
        Published(purpose, date.Year).Where(r => r.EffectiveFrom <= date).MaxBy(r => r.EffectiveFrom);

    /// <summary>Último día de vigencia: la víspera de la siguiente publicada o el 31 de diciembre.</summary>
    public DateOnly EffectiveTo(StandardMileageRate rate)
    {
        var next = Published(rate.Purpose, rate.EffectiveFrom.Year)
            .Where(r => r.EffectiveFrom > rate.EffectiveFrom)
            .MinBy(r => r.EffectiveFrom);
        return next?.EffectiveFrom.AddDays(-1) ?? new DateOnly(rate.EffectiveFrom.Year, 12, 31);
    }

    /// <summary>Lo fijado en el viaje manda; sin eso se calcula con la tasa de su fecha, sin reescribirlo.</summary>
    public TripDeduction Resolve(TripDeductionFacts trip)
    {
        if (trip.Status == TripStatus.Cancelled)
            return new(TripDeductionStatus.Cancelled);
        if (!TripPurpose.IsDeductible(trip.Purpose))
            return new(TripDeductionStatus.NotDeductible);
        if (trip.Status != TripStatus.Completed)
            return new(TripDeductionStatus.Pending);
        if (trip is { RateId: { } id, RatePerMile: { } fixedRate, Amount: { } amount })
            return new(TripDeductionStatus.Calculated, Versions.FirstOrDefault(v => v.Id == id), fixedRate, amount);
        return InForce(trip.Purpose, LocalDate(trip.StartedAtUtc)) is { } rate
            ? new(
                TripDeductionStatus.Calculated,
                rate,
                rate.RatePerMile,
                MileageAmount.For(trip.DistanceMeters, rate.RatePerMile),
                CalculatedLater: true
            )
            : new(TripDeductionStatus.RateMissing);
    }

    private IEnumerable<StandardMileageRate> Published(string purpose, int year) =>
        Versions.Where(r =>
            r.Status == StandardMileageRateStatus.Published && r.Purpose == purpose && r.EffectiveFrom.Year == year
        );
}
