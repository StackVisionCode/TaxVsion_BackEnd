using TaxVision.Mobile.Application.Trips.Abstractions;

namespace TaxVision.Mobile.Application.Platform.MileageRates;

/// <summary>Catálogo completo del IRS con su historial, lo más nuevo primero.</summary>
public sealed record ListStandardRateVersionsQuery;

public static class ListStandardRateVersionsHandler
{
    public static async Task<IReadOnlyList<StandardRateItem>> Handle(
        ListStandardRateVersionsQuery query,
        IStandardMileageRates rates,
        CancellationToken ct
    )
    {
        var all = await rates.AllAsync(ct);
        return all.OrderByDescending(r => r.EffectiveFrom)
            .ThenBy(r => r.Purpose)
            .ThenByDescending(r => r.Version)
            .Select(r => StandardRateItem.From(r, all))
            .ToArray();
    }
}
