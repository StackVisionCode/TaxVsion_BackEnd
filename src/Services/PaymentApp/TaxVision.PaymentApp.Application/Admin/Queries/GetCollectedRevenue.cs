using BuildingBlocks.Results;

namespace TaxVision.PaymentApp.Application.Admin.Queries;

/// <summary>Cobrado de la plataforma en un rango (máximo 366 días). <c>groupBy</c>: month, type o month,type.</summary>
public sealed record GetCollectedRevenueQuery(DateTime FromUtc, DateTime ToUtc, string? GroupBy);

public sealed record CollectedRevenueBucket(
    int? Year,
    int? Month,
    string? Type,
    string Currency,
    long GrossCents,
    long RefundedCents,
    long NetCents,
    int Payments
);

public sealed record CollectedRevenueTotal(
    string Currency,
    long GrossCents,
    long RefundedCents,
    long NetCents,
    int Payments
);

public sealed record CollectedRevenueDto(
    IReadOnlyList<CollectedRevenueBucket> Buckets,
    IReadOnlyList<CollectedRevenueTotal> Totals,
    string Definition
);

public static class GetCollectedRevenueHandler
{
    public const int MaxRangeDays = 366;

    // Una sola fórmula, documentada en la respuesta.
    public const string Definition =
        "Cash basis. Gross: charges paid in the range, by paid date. Refunded: refunds issued in the range, by "
        + "refund date, attributed to the original charge type. Net = gross - refunded. Chargebacks are not "
        + "subtracted; see payment stats. Amounts in cents, never mixed across currencies.";

    public static async Task<Result<CollectedRevenueDto>> Handle(
        GetCollectedRevenueQuery query,
        ISaaSPaymentAdminReader reader,
        CancellationToken ct
    )
    {
        var range = ValidateRange(query.FromUtc, query.ToUtc, "Revenue");
        if (range.IsFailure)
            return Result.Failure<CollectedRevenueDto>(range.Error);

        var grouping = ParseGroupBy(query.GroupBy);
        if (grouping is null)
            return Result.Failure<CollectedRevenueDto>(
                new Error("Revenue.InvalidGroupBy", "groupBy must be month, type or month,type.")
            );
        var (byMonth, byType) = grouping.Value;

        var paid = await reader.SumPaidAsync(query.FromUtc, query.ToUtc, ct);
        var refunded = await reader.SumRefundedAsync(query.FromUtc, query.ToUtc, ct);

        var rows = paid.Select(r => (Row: r, Gross: r.AmountCents, Refunded: 0L, Payments: r.Count))
            .Concat(refunded.Select(r => (Row: r, Gross: 0L, Refunded: r.AmountCents, Payments: 0)))
            .ToList();

        var buckets = rows.GroupBy(x =>
                (
                    Year: byMonth ? x.Row.Year : (int?)null,
                    Month: byMonth ? x.Row.Month : (int?)null,
                    Type: byType ? x.Row.Type.ToString() : null,
                    x.Row.Currency
                )
            )
            .Select(g => Bucket(g.Key.Year, g.Key.Month, g.Key.Type, g.Key.Currency, g))
            .OrderBy(b => b.Year)
            .ThenBy(b => b.Month)
            .ThenBy(b => b.Type)
            .ThenBy(b => b.Currency)
            .ToList();

        var totals = rows.GroupBy(x => x.Row.Currency)
            .Select(g =>
            {
                var bucket = Bucket(null, null, null, g.Key, g);
                return new CollectedRevenueTotal(
                    bucket.Currency,
                    bucket.GrossCents,
                    bucket.RefundedCents,
                    bucket.NetCents,
                    bucket.Payments
                );
            })
            .OrderBy(t => t.Currency)
            .ToList();

        return Result.Success(new CollectedRevenueDto(buckets, totals, Definition));
    }

    internal static Result ValidateRange(DateTime fromUtc, DateTime toUtc, string prefix) =>
        toUtc <= fromUtc || (toUtc - fromUtc).TotalDays > MaxRangeDays
            ? Result.Failure(
                new Error($"{prefix}.InvalidRange", $"toUtc must be after fromUtc and within {MaxRangeDays} days.")
            )
            : Result.Success();

    private static (bool ByMonth, bool ByType)? ParseGroupBy(string? groupBy)
    {
        var parts = (groupBy ?? "month")
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(p => p.ToLowerInvariant())
            .ToHashSet();
        if (parts.Count == 0 || parts.Any(p => p is not ("month" or "type")))
            return null;
        return (parts.Contains("month"), parts.Contains("type"));
    }

    private static CollectedRevenueBucket Bucket(
        int? year,
        int? month,
        string? type,
        string currency,
        IEnumerable<(RevenueRow Row, long Gross, long Refunded, int Payments)> rows
    )
    {
        var list = rows.ToList();
        var gross = list.Sum(x => x.Gross);
        var refunded = list.Sum(x => x.Refunded);
        return new CollectedRevenueBucket(
            year,
            month,
            type,
            currency,
            gross,
            refunded,
            gross - refunded,
            list.Sum(x => x.Payments)
        );
    }
}
