using BuildingBlocks.Results;

namespace TaxVision.PaymentClient.Application.Admin.Queries;

/// <summary>GMV oficina → cliente y fee de plataforma por mes (NEW-PCL-02). Rango máximo 366 días.</summary>
public sealed record GetClientPaymentsStatsQuery(DateTime FromUtc, DateTime ToUtc);

public sealed record ClientPaymentsStatsDto(
    DateTime FromUtc,
    DateTime ToUtc,
    IReadOnlyList<ClientPaymentsMonth> Months,
    string Definition
);

public static class GetClientPaymentsStatsHandler
{
    public const int MaxRangeDays = 366;

    public const string Definition =
        "GMV: amounts paid by clients to offices in the range, by paid date, before refunds. Platform fee: the "
        + "application fee recorded on those charges. Failed: charges created in the range that failed. Cents, "
        + "never mixed across currencies.";

    public static async Task<Result<ClientPaymentsStatsDto>> Handle(
        GetClientPaymentsStatsQuery query,
        ITenantPaymentAdminReader reader,
        CancellationToken ct
    )
    {
        if (query.ToUtc <= query.FromUtc || (query.ToUtc - query.FromUtc).TotalDays > MaxRangeDays)
            return Result.Failure<ClientPaymentsStatsDto>(
                new Error(
                    "ClientPaymentsStats.InvalidRange",
                    $"toUtc must be after fromUtc and within {MaxRangeDays} days."
                )
            );

        var months = await reader.GmvByMonthAsync(query.FromUtc, query.ToUtc, ct);
        return Result.Success(new ClientPaymentsStatsDto(query.FromUtc, query.ToUtc, months, Definition));
    }
}
