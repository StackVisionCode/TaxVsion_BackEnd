using TaxVision.Auth.Domain.Platform;

namespace TaxVision.Auth.Application.Abstractions;

/// <summary>Revisiones de accesos (V2-F4-L05), siempre de la oficina de plataforma. Sin borrado.</summary>
public interface IPlatformAccessReviewRepository
{
    Task<PlatformAccessReview?> GetAsync(Guid id, CancellationToken ct);

    /// <summary>La más reciente primero.</summary>
    Task<IReadOnlyList<PlatformAccessReview>> ListAsync(CancellationToken ct);

    /// <summary>Lectura previa: operadores activos de plataforma, a quienes la revisión debe cubrir.</summary>
    Task<IReadOnlyList<Guid>> GetActiveOperatorIdsAsync(CancellationToken ct);

    Task AddAsync(PlatformAccessReview review, CancellationToken ct);
}
