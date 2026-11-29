using TaxVision.Campaigns.Domain.FreeChannels;

namespace TaxVision.Campaigns.Application.FreeChannels.Abstractions;

/// <summary>La única fila de la política de Push e In-App y su historial.</summary>
public interface IFreeChannelPolicyRepository
{
    /// <summary>La política para cambiarla. Null si nunca se cambió (rigen los valores aprobados).</summary>
    Task<FreeChannelPolicy?> GetAsync(CancellationToken ct);

    /// <summary>Solo los valores vigentes, sin seguimiento (lectura de la caché).</summary>
    Task<FreeChannelLimits?> GetLimitsAsync(CancellationToken ct);

    /// <summary>Últimos cambios, lo más nuevo primero.</summary>
    Task<IReadOnlyList<FreeChannelPolicyChange>> ListChangesAsync(int take, CancellationToken ct);

    Task AddAsync(FreeChannelPolicy policy, CancellationToken ct);
}
