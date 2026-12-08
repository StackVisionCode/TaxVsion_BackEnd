using TaxVision.Mobile.Application.Trips.Abstractions;
using TaxVision.Mobile.Domain.Trips;

namespace TaxVision.Mobile.Application.Platform.MileageRates;

public sealed record MileagePolicyChangeItem(
    int YearsBefore,
    int YearsAfter,
    string Reason,
    Guid ChangedBy,
    DateTime AtUtc
);

/// <summary>Años mínimos que se conserva el recorrido GPS, con los últimos cambios.</summary>
public sealed record MileagePolicyResponse(
    int MinimumRetentionYears,
    int LowestYears,
    int HighestYears,
    IReadOnlyList<MileagePolicyChangeItem> Changes
)
{
    private const int HistorySize = 50;

    public static async Task<MileagePolicyResponse> ReadAsync(IMileagePolicyRepository policies, CancellationToken ct)
    {
        var policy = await policies.GetAsync(ct);
        var changes = await policies.ListChangesAsync(HistorySize, ct);
        return new(
            policy?.MinimumRetentionYears ?? MileagePolicy.DefaultMinimumYears,
            MileagePolicy.LowestMinimumYears,
            MileagePolicy.HighestMinimumYears,
            changes
                .Select(c => new MileagePolicyChangeItem(c.YearsBefore, c.YearsAfter, c.Reason, c.ChangedBy, c.AtUtc))
                .ToArray()
        );
    }
}

public sealed record GetMileagePolicyQuery;

public static class GetMileagePolicyHandler
{
    public static Task<MileagePolicyResponse> Handle(
        GetMileagePolicyQuery query,
        IMileagePolicyRepository policies,
        CancellationToken ct
    ) => MileagePolicyResponse.ReadAsync(policies, ct);
}
