using BuildingBlocks.Results;
using TaxVision.FinancialInsights.Application.Imports;

namespace TaxVision.FinancialInsights.Application.Platform;

// V2-F8-L12: lecturas de plataforma, solo metadatos. Sin archivos, clientes ni contenido de los documentos.

public sealed record GetFinancialOperationsSummaryQuery;

public sealed record FinancialReasonCount(string Code, int Count)
{
    public string Code { get; init; } = ImportFailureReasons.ForResponse(Code)!;
}

/// <summary>OCR fallidos o en revisión por código, procesos atascados y reservas de IA caducadas (todas las oficinas).</summary>
public sealed record FinancialOperationsSummaryResponse(
    int Failed,
    IReadOnlyList<FinancialReasonCount> FailedByReason,
    int NeedsReview,
    IReadOnlyList<FinancialReasonCount> ReviewByReason,
    int StuckProcessing,
    int ExpiredReservations,
    DateTime? OldestExpiredReservationAtUtc,
    int ExpiredAfterMinutes
);

public sealed record GetAiUsageQuery(DateTime? FromUtc = null, DateTime? ToUtc = null);

/// <summary>Coste estimado con el precio por millón de tokens guardado en base; null si el modelo no tiene precio.</summary>
public sealed record AiModelUsage(
    string Model,
    int Documents,
    long InputTokens,
    long OutputTokens,
    decimal? EstimatedCostUsd
);

public sealed record AiUsageResponse(DateTime FromUtc, DateTime ToUtc, IReadOnlyList<AiModelUsage> Models);

/// <summary>Lecturas que cruzan oficinas a propósito (solo PlatformAdmin).</summary>
public interface IFinancialPlatformOperationsReader
{
    Task<FinancialOperationsSummaryResponse> GetOperationsSummaryAsync(CancellationToken ct);

    Task<IReadOnlyList<AiModelUsage>> ListAiUsageAsync(DateTime fromUtc, DateTime toUtc, CancellationToken ct);

    DateTime UtcNow { get; }
}

public static class GetFinancialOperationsSummaryHandler
{
    public static Task<FinancialOperationsSummaryResponse> Handle(
        GetFinancialOperationsSummaryQuery _,
        IFinancialPlatformOperationsReader reader,
        CancellationToken ct
    ) => reader.GetOperationsSummaryAsync(ct);
}

public static class GetAiUsageHandler
{
    public const int MaxDays = 366;

    public static async Task<Result<AiUsageResponse>> Handle(
        GetAiUsageQuery query,
        IFinancialPlatformOperationsReader reader,
        CancellationToken ct
    )
    {
        // Sin ventana: el mes UTC en curso.
        var now = reader.UtcNow;
        var from = query.FromUtc ?? new DateTime(now.Year, now.Month, 1, 0, 0, 0, DateTimeKind.Utc);
        var to = query.ToUtc ?? from.AddMonths(1);
        if (from >= to || (to - from).TotalDays > MaxDays)
            return Result.Failure<AiUsageResponse>(
                new Error(
                    "FinancialUsage.InvalidRange",
                    "The window must start before it ends and span at most a year."
                )
            );
        return Result.Success(new AiUsageResponse(from, to, await reader.ListAiUsageAsync(from, to, ct)));
    }
}
