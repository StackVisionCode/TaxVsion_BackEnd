using TaxVision.Mobile.Domain.Trips;

namespace TaxVision.Mobile.Application.Staff;

public sealed record StaffPurposeTotal(string Purpose, int Trips, double Miles, decimal? EstimatedAmount);

/// <summary>Total en una moneda.</summary>
public sealed record StaffCurrencyAmount(string Currency, decimal Amount);

public sealed record StaffVehicleTotal(Guid VehicleId, string Plate, int Trips, double Miles);

public sealed record StaffMonthTotal(int Month, IReadOnlyDictionary<string, double> MilesByPurpose);

/// <summary>Millas y deducción por tasa del IRS: un año con cambio a mitad sale en dos filas.</summary>
public sealed record StaffRatePeriodTotal(
    string Purpose,
    decimal RatePerMile,
    DateOnly? EffectiveFrom,
    DateOnly? EffectiveTo,
    string? Source,
    int Trips,
    double Miles,
    decimal Amount
);

/// <summary>
/// <c>EstimatedAmount</c> es la deducción estimada (siempre en USD). <c>Reimbursements</c>, aparte, lo que reembolsa la
/// oficina: montos de monedas distintas nunca se suman.
/// </summary>
public sealed record StaffMileageSummaryResponse(
    int TaxYear,
    int CompletedTrips,
    double TotalMiles,
    decimal? EstimatedAmount,
    IReadOnlyList<StaffPurposeTotal> ByPurpose,
    IReadOnlyList<StaffVehicleTotal> ByVehicle,
    IReadOnlyList<StaffMonthTotal> ByMonth,
    int InProgressTrips,
    IReadOnlyList<StaffCurrencyAmount> EstimatedAmounts,
    IReadOnlyList<StaffRatePeriodTotal> ByRatePeriod,
    IReadOnlyList<StaffCurrencyAmount> Reimbursements,
    int TripsWithoutRate
);

/// <summary>Resumen del año: solo viajes terminados suman; los en curso se cuentan aparte.</summary>
public static class StaffMileageSummary
{
    public static StaffMileageSummaryResponse Build(
        int taxYear,
        IReadOnlyList<StaffTripRow> rows,
        IReadOnlyList<RatePeriod> officeRates,
        StandardRateBook book
    )
    {
        var trips = rows.Where(r => r.Status == TripStatus.Completed)
            .Select(r => (Row: r, Deduction: book.Resolve(r.DeductionFacts())))
            .ToArray();
        var total = trips.Sum(t => t.Deduction.Amount ?? 0m);
        return new(
            taxYear,
            trips.Length,
            Miles(trips.Select(t => t.Row)),
            total,
            trips
                .GroupBy(t => t.Row.Purpose)
                .Select(g => new StaffPurposeTotal(
                    g.Key,
                    g.Count(),
                    Miles(g.Select(t => t.Row)),
                    g.Sum(t => t.Deduction.Amount ?? 0m)
                ))
                .OrderByDescending(p => p.Miles)
                .ToArray(),
            trips
                .GroupBy(t => (t.Row.VehicleId, t.Row.VehiclePlate))
                .Select(g => new StaffVehicleTotal(
                    g.Key.VehicleId,
                    g.Key.VehiclePlate,
                    g.Count(),
                    Miles(g.Select(t => t.Row))
                ))
                .OrderByDescending(v => v.Miles)
                .ToArray(),
            Enumerable
                .Range(1, 12)
                .Select(month => new StaffMonthTotal(
                    month,
                    trips
                        .Select(t => t.Row)
                        .Where(r => book.LocalDate(r.StartedAtUtc).Month == month)
                        .GroupBy(r => r.Purpose)
                        .ToDictionary(g => g.Key, Miles)
                ))
                .ToArray(),
            rows.Count(r => r.Status is TripStatus.InProgress or TripStatus.Paused),
            trips.Any(t => t.Deduction.Amount is not null) ? [new(StandardMileageRate.UsDollar, total)] : [],
            ByRatePeriod(trips, book),
            Reimbursements(trips.Select(t => t.Row.Reimbursement(officeRates, book))),
            trips.Count(t => t.Deduction.Status == TripDeductionStatus.RateMissing)
        );
    }

    private static StaffRatePeriodTotal[] ByRatePeriod(
        IEnumerable<(StaffTripRow Row, TripDeduction Deduction)> trips,
        StandardRateBook book
    ) =>
        trips
            .Where(t => t.Deduction.RatePerMile is not null)
            .GroupBy(t => (t.Row.Purpose, Rate: t.Deduction.RatePerMile!.Value, Version: t.Deduction.Rate))
            .Select(g => new StaffRatePeriodTotal(
                g.Key.Purpose,
                g.Key.Rate,
                g.Key.Version?.EffectiveFrom,
                g.Key.Version is { } version ? book.EffectiveTo(version) : null,
                g.Key.Version?.Source,
                g.Count(),
                Miles(g.Select(t => t.Row)),
                g.Sum(t => t.Deduction.Amount ?? 0m)
            ))
            .OrderBy(t => t.Purpose)
            .ThenBy(t => t.EffectiveFrom)
            .ToArray();

    private static StaffCurrencyAmount[] Reimbursements(IEnumerable<OfficeReimbursement?> reimbursements) =>
        reimbursements
            .OfType<OfficeReimbursement>()
            .GroupBy(r => r.Currency)
            .Select(g => new StaffCurrencyAmount(g.Key, g.Sum(r => r.Amount)))
            .OrderByDescending(a => a.Amount)
            .ToArray();

    private static double Miles(IEnumerable<StaffTripRow> rows) =>
        rows.Sum(r => r.DistanceMeters) / MileageAmount.MetersPerMile;
}
