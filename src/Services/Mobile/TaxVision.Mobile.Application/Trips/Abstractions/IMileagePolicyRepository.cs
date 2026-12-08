using TaxVision.Mobile.Domain.Trips;

namespace TaxVision.Mobile.Application.Trips.Abstractions;

/// <summary>La única fila de la regla de kilometraje de la plataforma y su historial.</summary>
public interface IMileagePolicyRepository
{
    /// <summary>Para cambiarla. Null si nunca se cambió (rigen siete años).</summary>
    Task<MileagePolicy?> GetAsync(CancellationToken ct);

    /// <summary>Días mínimos que se conserva el recorrido GPS.</summary>
    Task<int> MinimumDaysAsync(CancellationToken ct);
    Task<IReadOnlyList<MileagePolicyChange>> ListChangesAsync(int take, CancellationToken ct);
    void Add(MileagePolicy policy);
}
