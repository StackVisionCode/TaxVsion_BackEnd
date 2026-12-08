using BuildingBlocks.Results;
using TaxVision.Mobile.Application.Trips.Abstractions;
using TaxVision.Mobile.Domain.Trips;

namespace TaxVision.Mobile.Application.Trips.Queries;

/// <summary>La oficina consulta las tasas del IRS de un año (solo lectura). Sin año, el que corre en la oficina.</summary>
public sealed record ListStandardRatesQuery(Guid TenantId, int? Year);

public sealed record OfficialRateResponse(
    Guid Id,
    string Purpose,
    decimal RatePerMile,
    string Currency,
    DateOnly EffectiveFrom,
    DateOnly EffectiveTo,
    bool InForce,
    string Source,
    string? SourceUrl
);

public sealed record OfficialRatesResponse(
    int Year,
    DateOnly Today,
    IReadOnlyList<int> Years,
    IReadOnlyList<OfficialRateResponse> Rates
);

public static class ListStandardRatesHandler
{
    public static async Task<Result<OfficialRatesResponse>> Handle(
        ListStandardRatesQuery q,
        IStandardMileageRates rates,
        TimeProvider clock,
        CancellationToken ct
    )
    {
        if (q.Year is < 2000 or > 2100)
            return Result.Failure<OfficialRatesResponse>(StandardMileageRateErrors.InvalidYear);
        var book = await rates.BookAsync(q.TenantId, ct);
        var today = book.LocalDate(clock.GetUtcNow().UtcDateTime);
        var year = q.Year ?? today.Year;
        var published = book.Versions.Where(r => r.Status == StandardMileageRateStatus.Published).ToArray();
        return Result.Success(
            new OfficialRatesResponse(
                year,
                today,
                published.Select(r => r.EffectiveFrom.Year).Append(today.Year).Distinct().OrderDescending().ToArray(),
                published
                    .Where(r => r.EffectiveFrom.Year == year)
                    .OrderBy(r => r.Purpose)
                    .ThenByDescending(r => r.EffectiveFrom)
                    .Select(r => new OfficialRateResponse(
                        r.Id,
                        r.Purpose,
                        r.RatePerMile,
                        r.Currency,
                        r.EffectiveFrom,
                        book.EffectiveTo(r),
                        book.InForce(r.Purpose, today)?.Id == r.Id,
                        r.Source,
                        r.SourceUrl
                    ))
                    .ToArray()
            )
        );
    }
}
