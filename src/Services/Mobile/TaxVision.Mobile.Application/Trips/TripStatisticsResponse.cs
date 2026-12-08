using TaxVision.Mobile.Domain.Trips;

namespace TaxVision.Mobile.Application.Trips;

/// <summary>
/// <c>EstimatedAmounts</c> es la deducción estimada con la tasa del IRS. <c>TripsWithoutRate</c> solo cuenta viajes
/// deducibles sin tasa para su fecha; los personales no.
/// </summary>
public sealed record TripStatisticsResponse(
    int TotalTrips,
    double TotalMiles,
    double TotalKilometers,
    double TotalDurationSeconds,
    int TripsThisWeek,
    double MilesThisWeek,
    int TripsThisMonth,
    double MilesThisMonth,
    int TripsThisYear,
    double MilesThisYear,
    double AverageTripMiles,
    double AverageTripDuration,
    IReadOnlyList<PurposeMileage> MilesByPurpose,
    IReadOnlyList<CurrencyEstimate> EstimatedAmounts,
    int TripsWithoutRate,
    string TimeZone,
    decimal DeductionThisMonth,
    decimal DeductionThisYear
);
