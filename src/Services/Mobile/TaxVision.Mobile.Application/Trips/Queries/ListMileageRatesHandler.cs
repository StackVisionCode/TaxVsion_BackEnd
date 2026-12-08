using BuildingBlocks.Common;
using BuildingBlocks.Results;
using TaxVision.Mobile.Application.Trips.Abstractions;
using TaxVision.Mobile.Domain.Trips;

namespace TaxVision.Mobile.Application.Trips.Queries;

public static class ListMileageRatesHandler
{
    public static async Task<Result<PagedResult<MileageRateResponse>>> Handle(
        ListMileageRatesQuery q,
        ITripRepository trips,
        IStandardMileageRates rates,
        TimeProvider clock,
        CancellationToken ct
    )
    {
        if (!TripValidation.ValidPage(q.Page, q.Size))
            return Result.Failure<PagedResult<MileageRateResponse>>(TripErrors.Invalid);
        var today = (await rates.BookAsync(q.TenantId, ct)).LocalDate(clock.GetUtcNow().UtcDateTime);
        var page = await trips.RatesAsync(q.TenantId, q.Page, q.Size, ct);
        return Result.Success(
            new PagedResult<MileageRateResponse>(
                page.Items.Select(r => MileageRateResponse.From(r, today)).ToArray(),
                page.Page,
                page.Size,
                page.TotalCount
            )
        );
    }
}
