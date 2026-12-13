using TaxVision.Customer.Domain.Privacy;

namespace TaxVision.Customer.Application.Abstractions;

/// <summary>PB-14 (D-95): clientes archivados sin actividad desde un corte y la constancia mensual por oficina.</summary>
public interface IArchivedClientReviewStore
{
    /// <summary>Oficinas con al menos un cliente archivado sin actividad desde <paramref name="cutoffUtc"/>.</summary>
    Task<IReadOnlyList<Guid>> ListTenantsWithStaleArchivedAsync(DateTime cutoffUtc, CancellationToken ct);

    Task<int> CountStaleArchivedAsync(Guid tenantId, DateTime cutoffUtc, CancellationToken ct);

    /// <summary>Los más antiguos primero, hasta <paramref name="take"/>.</summary>
    Task<IReadOnlyList<StaleArchivedClient>> ListStaleArchivedAsync(
        Guid tenantId,
        DateTime cutoffUtc,
        int take,
        CancellationToken ct
    );

    Task<bool> WasReviewedAsync(Guid tenantId, int period, CancellationToken ct);

    Task AddAsync(ArchivedClientReview review, CancellationToken ct);
}

/// <summary>Cliente archivado en la lista de revisión. La actividad es la última fecha que guarda Customer.</summary>
public sealed record StaleArchivedClient(
    Guid Id,
    string DisplayName,
    DateTime? ArchivedAtUtc,
    DateTime LastActivityAtUtc
);
