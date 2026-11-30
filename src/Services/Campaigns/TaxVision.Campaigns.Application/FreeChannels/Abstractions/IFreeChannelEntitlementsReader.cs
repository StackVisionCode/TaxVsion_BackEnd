using TaxVision.Campaigns.Domain.FreeChannels;

namespace TaxVision.Campaigns.Application.FreeChannels.Abstractions;

/// <summary>
/// Valores de Push e In-App de la oficina desde la proyección local de la foto de derechos (sin llamar a
/// Subscription). Sin proyección o sin la clave, los de plataforma.
/// </summary>
public interface IFreeChannelEntitlementsReader
{
    Task<FreeChannelEntitlements> GetAsync(Guid tenantId, CancellationToken ct);
}
