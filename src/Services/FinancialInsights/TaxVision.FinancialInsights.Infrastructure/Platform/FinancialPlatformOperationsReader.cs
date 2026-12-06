using Microsoft.EntityFrameworkCore;
using TaxVision.FinancialInsights.Application.Platform;
using TaxVision.FinancialInsights.Domain.Imports;
using TaxVision.FinancialInsights.Domain.Platform;
using TaxVision.FinancialInsights.Infrastructure.Persistence;

namespace TaxVision.FinancialInsights.Infrastructure.Platform;

// IgnoreQueryFilters: lecturas de plataforma (solo PlatformAdmin), cruzan oficinas a propósito.
public sealed class FinancialPlatformOperationsReader(FinancialInsightsDbContext db, TimeProvider clock)
    : IFinancialPlatformOperationsReader
{
    // Mismo plazo con el que el worker da por interrumpido un documento en proceso.
    public static readonly TimeSpan ExpiredAfter = TimeSpan.FromMinutes(30);

    public DateTime UtcNow => clock.GetUtcNow().UtcDateTime;

    public async Task<FinancialOperationsSummaryResponse> GetOperationsSummaryAsync(CancellationToken ct)
    {
        var cutoff = UtcNow - ExpiredAfter;
        var documents = db.ImportDocuments.IgnoreQueryFilters().AsNoTracking();
        var failed = await ByReasonAsync(documents.Where(d => d.Status == ImportDocumentStatus.Failed), ct);
        var review = await ByReasonAsync(documents.Where(d => d.Status == ImportDocumentStatus.NeedsReview), ct);
        var stuck = await documents.CountAsync(
            d => d.Status == ImportDocumentStatus.Processing && d.UpdatedAtUtc <= cutoff,
            ct
        );

        var expired = db
            .AiProcessingReservations.IgnoreQueryFilters()
            .AsNoTracking()
            .Where(r => r.CompletedAtUtc == null && r.ReservedAtUtc <= cutoff);
        var expiredCount = await expired.CountAsync(ct);
        var oldest = expiredCount == 0 ? null : (DateTime?)await expired.MinAsync(r => r.ReservedAtUtc, ct);

        return new FinancialOperationsSummaryResponse(
            failed.Sum(r => r.Count),
            failed,
            review.Sum(r => r.Count),
            review,
            stuck,
            expiredCount,
            oldest,
            (int)ExpiredAfter.TotalMinutes
        );
    }

    public async Task<IReadOnlyList<AiModelUsage>> ListAiUsageAsync(
        DateTime fromUtc,
        DateTime toUtc,
        CancellationToken ct
    )
    {
        // Solo reservas con uso registrado dentro de la ventana.
        var rows = await db
            .AiProcessingReservations.IgnoreQueryFilters()
            .AsNoTracking()
            .Where(r => r.CompletedAtUtc != null && r.CompletedAtUtc >= fromUtc && r.CompletedAtUtc < toUtc)
            .GroupBy(r => r.Model)
            .Select(g => new
            {
                Model = g.Key,
                Documents = g.Count(),
                Input = g.Sum(r => (long)r.InputTokens),
                Output = g.Sum(r => (long)r.OutputTokens),
            })
            .ToListAsync(ct);

        var prices = (await db.AiModelPrices.AsNoTracking().ToListAsync(ct))
            .GroupBy(p => p.Model, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(
                g => g.Key,
                g => g.OrderBy(p => p.EffectiveFromUtc).ToList(),
                StringComparer.OrdinalIgnoreCase
            );

        var usage = new List<AiModelUsage>(rows.Count);
        foreach (var r in rows)
        {
            var cost = prices.TryGetValue(r.Model, out var versions)
                ? await CostOfAsync(r.Model, versions, r.Input, r.Output, fromUtc, toUtc, ct)
                : (decimal?)null;
            usage.Add(new AiModelUsage(r.Model, r.Documents, r.Input, r.Output, cost));
        }

        return usage
            .OrderByDescending(r => r.InputTokens + r.OutputTokens)
            .ThenBy(r => r.Model, StringComparer.Ordinal)
            .ToList();
    }

    // Cada documento al precio vigente cuando se completó; antes de la primera versión rige la primera.
    private async Task<decimal> CostOfAsync(
        string model,
        IReadOnlyList<AiModelPrice> versions,
        long input,
        long output,
        DateTime fromUtc,
        DateTime toUtc,
        CancellationToken ct
    )
    {
        if (versions.Count == 1)
            return versions[0].CostOf(input, output);

        var total = 0m;
        for (var i = 0; i < versions.Count; i++)
        {
            var start = i == 0 ? fromUtc : Max(fromUtc, versions[i].EffectiveFromUtc);
            var end = i == versions.Count - 1 ? toUtc : Min(toUtc, versions[i + 1].EffectiveFromUtc);
            if (start >= end)
                continue;
            var slice = db
                .AiProcessingReservations.IgnoreQueryFilters()
                .AsNoTracking()
                .Where(r => r.Model == model && r.CompletedAtUtc >= start && r.CompletedAtUtc < end);
            total += versions[i]
                .CostOf(
                    await slice.SumAsync(r => (long)r.InputTokens, ct),
                    await slice.SumAsync(r => (long)r.OutputTokens, ct)
                );
        }

        return total;
    }

    private static DateTime Max(DateTime a, DateTime b) => a > b ? a : b;

    private static DateTime Min(DateTime a, DateTime b) => a < b ? a : b;

    private static async Task<IReadOnlyList<FinancialReasonCount>> ByReasonAsync(
        IQueryable<ImportDocument> documents,
        CancellationToken ct
    )
    {
        // El motivo es un código del worker (p. ej. ProcessingError), nunca texto del documento.
        var rows = await documents
            .GroupBy(d => d.FailureReason)
            .Select(g => new { Reason = g.Key, Count = g.Count() })
            .ToListAsync(ct);
        return rows.Select(r => new FinancialReasonCount(r.Reason ?? "unknown", r.Count))
            .OrderByDescending(r => r.Count)
            .ThenBy(r => r.Code, StringComparer.Ordinal)
            .ToList();
    }
}
