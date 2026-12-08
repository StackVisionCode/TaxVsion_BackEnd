using BuildingBlocks.Results;
using TaxVision.Mobile.Domain.Trips;

namespace TaxVision.Mobile.Application.Platform.MileageRates;

/// <summary>Qué cambiaría si se recalculan los viajes cerrados de un propósito y un año. No cambia nada.</summary>
public sealed record PreviewDeductionRecalculationQuery(string? Purpose, int Year);

public sealed record DeductionRecalculationPreview(
    string Purpose,
    int Year,
    int Trips,
    int Offices,
    decimal AmountBefore,
    decimal AmountAfter
);

public static class PreviewDeductionRecalculationHandler
{
    public static async Task<Result<DeductionRecalculationPreview>> Handle(
        PreviewDeductionRecalculationQuery query,
        ITripDeductionRecalculation recalculation,
        CancellationToken ct
    )
    {
        if (DeductionRecalculationInput.Validate(query.Purpose, query.Year) is { } invalid)
            return Result.Failure<DeductionRecalculationPreview>(invalid);
        var outdated = await recalculation.FindAsync(query.Purpose!, query.Year, int.MaxValue, ct);
        return Result.Success(
            new DeductionRecalculationPreview(
                query.Purpose!,
                query.Year,
                outdated.Count,
                outdated.Select(o => o.TenantId).Distinct().Count(),
                outdated.Sum(o => o.AmountBefore),
                outdated.Sum(o => o.AmountAfter)
            )
        );
    }
}

internal static class DeductionRecalculationInput
{
    public static Error? Validate(string? purpose, int year) =>
        !TripPurpose.IsDeductible(purpose) ? StandardMileageRateErrors.InvalidPurpose
        : year is < 2000 or > 2100 ? StandardMileageRateErrors.InvalidYear
        : null;
}
