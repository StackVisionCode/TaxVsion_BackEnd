using TaxVision.Mobile.Domain.Trips;

namespace TaxVision.Mobile.Application.Trips;

/// <summary>
/// Deducción estimada de un viaje con la tasa del IRS. <c>Status</c>: Calculated, Pending, NotDeductible, RateMissing o
/// Cancelled. Solo Calculated trae tasa e importe.
/// </summary>
public sealed record TripDeductionResponse(
    string Status,
    decimal? RatePerMile,
    string Currency,
    decimal? Amount,
    string? Source,
    string? SourceUrl,
    DateOnly? EffectiveFrom,
    DateOnly? EffectiveTo,
    int? RateVersion,
    bool CalculatedLater
)
{
    public static TripDeductionResponse From(TripDeduction deduction, StandardRateBook book) =>
        new(
            deduction.Status.ToString(),
            deduction.RatePerMile,
            StandardMileageRate.UsDollar,
            deduction.Amount,
            deduction.Rate?.Source,
            deduction.Rate?.SourceUrl,
            deduction.Rate?.EffectiveFrom,
            deduction.Rate is { } rate ? book.EffectiveTo(rate) : null,
            deduction.Rate?.Version,
            deduction.CalculatedLater
        );
}
