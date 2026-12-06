using TaxVision.Subscription.Domain.Metrics;

namespace TaxVision.Subscription.Application.Abstractions;

/// <summary>V2-F6-L09: fotos mensuales del MRR contratado (una por mes y moneda).</summary>
public interface IMrrSnapshotRepository
{
    Task<bool> ExistsAsync(DateTime monthStartUtc, CancellationToken ct = default);

    /// <summary>Las fotos del mes con sus oficinas, una por moneda.</summary>
    Task<IReadOnlyList<MrrMonthlySnapshot>> GetMonthAsync(DateTime monthStartUtc, CancellationToken ct = default);

    Task AddAsync(MrrMonthlySnapshot snapshot, CancellationToken ct = default);
}
