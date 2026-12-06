using System.Globalization;
using BuildingBlocks.Results;
using TaxVision.Subscription.Domain.Metrics;
using TaxVision.Subscription.Domain.Subscriptions;

namespace TaxVision.Subscription.Application.Admin.Queries;

/// <summary>
/// V2-F6-L08: métricas comerciales de plataforma: suscripciones por estado y plan, altas, cancelaciones y
/// expiraciones por mes (UTC) y MRR/ARR contratado con <see cref="ContractedMrrCalculator"/>. Sin datos de clientes.
/// </summary>
public sealed record GetCommercialMetricsQuery(int Months = 12);

public sealed record SubscriptionStatusCount(string Status, int Count);

public sealed record SubscriptionPlanCount(string PlanCode, string Status, int Count);

/// <summary>Movimientos de un mes (yyyy-MM, UTC).</summary>
public sealed record SubscriptionMonthMovement(string Month, int New, int Cancelled, int Expired);

public sealed record ContractedMrrResponse(string Currency, long MrrCents, long ArrCents, int PayingOffices);

public sealed record CommercialMetricsResponse(
    DateTime AsOfUtc,
    IReadOnlyList<SubscriptionStatusCount> SubscriptionsByStatus,
    IReadOnlyList<SubscriptionPlanCount> SubscriptionsByPlan,
    IReadOnlyList<SubscriptionMonthMovement> Months,
    IReadOnlyList<ContractedMrrResponse> ContractedMrr
);

/// <summary>Una suscripción de cualquier oficina, solo con lo que cuentan las métricas.</summary>
public sealed record SubscriptionMetricRow(
    Guid TenantId,
    string PlanCode,
    SubscriptionStatus Status,
    DateTime CreatedAtUtc,
    DateTime? CancelledAtUtc,
    DateTime? ExpiredAtUtc
);

/// <summary>Lecturas de plataforma para las métricas comerciales. Cruza oficinas a propósito.</summary>
public interface ICommercialMetricsReader
{
    Task<IReadOnlyList<SubscriptionMetricRow>> ListSubscriptionsAsync(CancellationToken ct = default);

    /// <summary>Cada oficina con lo que la fórmula del MRR necesita, a la fecha dada.</summary>
    Task<IReadOnlyList<MrrOffice>> ListMrrOfficesAsync(DateTime nowUtc, CancellationToken ct = default);
}

public static class GetCommercialMetricsHandler
{
    public const int MaxMonths = 24;

    public static async Task<Result<CommercialMetricsResponse>> Handle(
        GetCommercialMetricsQuery query,
        ICommercialMetricsReader reader,
        TimeProvider clock,
        CancellationToken ct
    )
    {
        if (query.Months is < 1 or > MaxMonths)
            return Result.Failure<CommercialMetricsResponse>(
                new Error("Metrics.InvalidWindow", $"Months must be between 1 and {MaxMonths}.")
            );

        var nowUtc = clock.GetUtcNow().UtcDateTime;
        var rows = await reader.ListSubscriptionsAsync(ct);
        var offices = await reader.ListMrrOfficesAsync(nowUtc, ct);

        var byStatus = rows.GroupBy(r => r.Status)
            .OrderBy(g => g.Key)
            .Select(g => new SubscriptionStatusCount(g.Key.ToString(), g.Count()))
            .ToList();
        var byPlan = rows.GroupBy(r => (r.PlanCode, r.Status))
            .OrderBy(g => g.Key.PlanCode, StringComparer.Ordinal)
            .ThenBy(g => g.Key.Status)
            .Select(g => new SubscriptionPlanCount(g.Key.PlanCode, g.Key.Status.ToString(), g.Count()))
            .ToList();

        var months = new List<SubscriptionMonthMovement>(query.Months);
        var current = new DateTime(nowUtc.Year, nowUtc.Month, 1, 0, 0, 0, DateTimeKind.Utc);
        for (var offset = query.Months - 1; offset >= 0; offset--)
        {
            var start = current.AddMonths(-offset);
            var end = start.AddMonths(1);
            months.Add(
                new SubscriptionMonthMovement(
                    start.ToString("yyyy-MM", CultureInfo.InvariantCulture),
                    rows.Count(r => r.CreatedAtUtc >= start && r.CreatedAtUtc < end),
                    rows.Count(r => r.CancelledAtUtc >= start && r.CancelledAtUtc < end),
                    rows.Count(r => r.ExpiredAtUtc >= start && r.ExpiredAtUtc < end)
                )
            );
        }

        var mrr = ContractedMrrCalculator
            .Calculate(offices)
            .Select(m => new ContractedMrrResponse(m.Currency, m.MrrCents, m.ArrCents, m.PayingOffices))
            .ToList();

        return Result.Success(new CommercialMetricsResponse(nowUtc, byStatus, byPlan, months, mrr));
    }
}
