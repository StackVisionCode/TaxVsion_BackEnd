using BuildingBlocks.Results;
using TaxVision.Mobile.Application.Trips.Abstractions;
using TaxVision.Mobile.Domain.Trips;

namespace TaxVision.Mobile.Application.Trips.Queries;

public static class MileageConfigurationHandler
{
    public static async Task<Result<MileageConfigurationResponse>> Handle(
        MileageConfigurationQuery q,
        IStandardMileageRates rates,
        TimeProvider clock,
        CancellationToken ct
    )
    {
        if (!TripPurpose.IsValid(q.Purpose) || q.Date < new DateOnly(1970, 1, 1))
            return Result.Failure<MileageConfigurationResponse>(TripErrors.Invalid);
        var book = await rates.BookAsync(q.TenantId, ct);
        // Sin fecha, la de hoy en la oficina.
        var date = q.Date ?? book.LocalDate(clock.GetUtcNow().UtcDateTime);
        var rate = book.InForce(q.Purpose, date);
        return Result.Success(
            new MileageConfigurationResponse(
                date,
                q.Purpose,
                "miles",
                rate?.Id,
                rate?.RatePerMile,
                rate?.Currency,
                rate is not null,
                TripPurpose.IsDeductible(q.Purpose),
                rate?.Source,
                rate?.SourceUrl,
                rate?.EffectiveFrom,
                rate is null ? null : book.EffectiveTo(rate)
            )
        );
    }
}
