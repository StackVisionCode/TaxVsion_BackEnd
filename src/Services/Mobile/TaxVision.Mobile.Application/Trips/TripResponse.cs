using TaxVision.Mobile.Domain.Trips;

namespace TaxVision.Mobile.Application.Trips;

/// <summary>
/// Viaje que ve el cliente. <c>RatePerMile</c>, <c>Currency</c> y <c>EstimatedAmount</c> repiten la deducción del IRS para
/// las apps ya instaladas (un viaje personal vale 0); las nuevas leen <c>Deduction</c>.
/// </summary>
public sealed record TripResponse(
    Guid Id,
    Guid ClientTripId,
    Guid VehicleId,
    string VehiclePlate,
    TripStatus Status,
    string Purpose,
    string? Notes,
    DateTime StartTime,
    DateTime? EndTime,
    double DistanceMeters,
    double DistanceMiles,
    double DistanceKm,
    double DurationSeconds,
    double AverageSpeedMph,
    double MaxSpeedMph,
    long Revision,
    long LastAcceptedPointSequence,
    Guid? MileageRateId,
    decimal? RatePerMile,
    string? Currency,
    decimal? EstimatedAmount,
    DateTime CreatedAt,
    DateTime UpdatedAt,
    bool Replayed,
    TripDeductionResponse Deduction,
    bool RouteIncomplete
)
{
    public static TripResponse From(Trip t, StandardRateBook book, bool replayed = false)
    {
        var deduction = book.Resolve(t.DeductionFacts());
        var personal = t.Status == TripStatus.Completed && deduction.Status == TripDeductionStatus.NotDeductible;
        decimal? amount = personal ? 0m : deduction.Amount;
        return new(
            t.Id,
            t.ClientTripId,
            t.VehicleId,
            t.VehiclePlate,
            t.Status,
            t.Purpose,
            t.Notes,
            t.StartedAtUtc,
            t.EndedAtUtc,
            t.DistanceMeters,
            t.DistanceMeters / MileageAmount.MetersPerMile,
            t.DistanceMeters / 1000,
            t.ActiveDurationSeconds,
            t.ActiveDurationSeconds > 0 ? t.DistanceMeters / t.ActiveDurationSeconds * 2.236936292 : 0,
            t.MaxSpeedMetersPerSecond * 2.236936292,
            t.Revision,
            t.LastPointSequence,
            deduction.Rate?.Id,
            deduction.RatePerMile,
            amount is null ? null : StandardMileageRate.UsDollar,
            amount,
            t.CreatedAtUtc,
            t.UpdatedAtUtc,
            replayed,
            TripDeductionResponse.From(deduction, book),
            t.IsRouteIncomplete
        );
    }
}
