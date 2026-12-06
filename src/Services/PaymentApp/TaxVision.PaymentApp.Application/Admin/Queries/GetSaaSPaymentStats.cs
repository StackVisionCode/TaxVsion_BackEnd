using BuildingBlocks.Results;

namespace TaxVision.PaymentApp.Application.Admin.Queries;

/// <summary>Conteo de cobros creados en el rango por estado (máximo 366 días).</summary>
public sealed record GetSaaSPaymentStatsQuery(DateTime FromUtc, DateTime ToUtc);

public sealed record SaaSPaymentStatsDto(
    DateTime FromUtc,
    DateTime ToUtc,
    int Succeeded,
    int Failed,
    int InDunning,
    int Refunded,
    int PartiallyRefunded,
    int ChargedBack,
    int ReviewPending
);

public static class GetSaaSPaymentStatsHandler
{
    public static async Task<Result<SaaSPaymentStatsDto>> Handle(
        GetSaaSPaymentStatsQuery query,
        ISaaSPaymentAdminReader reader,
        CancellationToken ct
    )
    {
        var range = GetCollectedRevenueHandler.ValidateRange(query.FromUtc, query.ToUtc, "PaymentStats");
        if (range.IsFailure)
            return Result.Failure<SaaSPaymentStatsDto>(range.Error);

        var counts = await reader.CountByStatusAsync(query.FromUtc, query.ToUtc, ct);
        return Result.Success(
            new SaaSPaymentStatsDto(
                query.FromUtc,
                query.ToUtc,
                counts.Succeeded,
                counts.Failed,
                counts.InDunning,
                counts.Refunded,
                counts.PartiallyRefunded,
                counts.ChargedBack,
                counts.ReviewPending
            )
        );
    }
}
