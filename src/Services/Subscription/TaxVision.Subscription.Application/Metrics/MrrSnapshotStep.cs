using TaxVision.Subscription.Application.Abstractions;
using TaxVision.Subscription.Application.Admin.Queries;
using TaxVision.Subscription.Domain.Metrics;

namespace TaxVision.Subscription.Application.Metrics;

/// <summary>
/// V2-F6-L09: la unidad del job mensual. Toma la foto de un mes cerrado con la fórmula única del MRR y la compara con
/// la del mes anterior. Idempotente: si el mes ya tiene foto no hace nada (y el índice único lo respalda).
/// </summary>
public static class MrrSnapshotStep
{
    /// <summary>Moneda de la foto vacía: deja marcado el mes aunque ninguna oficina pague.</summary>
    public const string DefaultCurrency = "USD";

    public static async Task<bool> TakeAsync(
        DateTime monthStartUtc,
        ICommercialMetricsReader reader,
        IMrrSnapshotRepository snapshots,
        DateTime nowUtc,
        CancellationToken ct
    )
    {
        if (await snapshots.ExistsAsync(monthStartUtc, ct))
            return false;

        var current = (await reader.ListMrrOfficesAsync(nowUtc, ct))
            .Where(ContractedMrrCalculator.Counts)
            .GroupBy(office => office.Currency.ToUpperInvariant())
            .ToDictionary(
                group => group.Key,
                group =>
                    (IReadOnlyDictionary<Guid, long>)
                        group
                            .GroupBy(office => office.TenantId)
                            .ToDictionary(
                                office => office.Key,
                                office => office.Sum(ContractedMrrCalculator.OfficeMrrCents)
                            ),
                StringComparer.Ordinal
            );
        var previous = (await snapshots.GetMonthAsync(monthStartUtc.AddMonths(-1), ct)).ToDictionary(
            snapshot => snapshot.Currency,
            snapshot => snapshot.OfficeValues(),
            StringComparer.Ordinal
        );

        // Cada moneda del mes y las que pagaban el mes anterior (sus bajas también cuentan).
        var currencies = current.Keys.Union(previous.Keys, StringComparer.Ordinal).ToList();
        if (currencies.Count == 0)
            currencies.Add(DefaultCurrency);

        foreach (var currency in currencies.OrderBy(c => c, StringComparer.Ordinal))
        {
            var snapshot = MrrMonthlySnapshot.Take(
                monthStartUtc,
                currency,
                current.GetValueOrDefault(currency) ?? new Dictionary<Guid, long>(),
                previous.GetValueOrDefault(currency),
                nowUtc
            );
            if (snapshot.IsFailure)
                return false;
            await snapshots.AddAsync(snapshot.Value, ct);
        }

        return true;
    }

    /// <summary>El mes que cierra una corrida: el anterior al de <paramref name="nowUtc"/>.</summary>
    public static DateTime ClosedMonthOf(DateTime nowUtc) =>
        new DateTime(nowUtc.Year, nowUtc.Month, 1, 0, 0, 0, DateTimeKind.Utc).AddMonths(-1);
}
