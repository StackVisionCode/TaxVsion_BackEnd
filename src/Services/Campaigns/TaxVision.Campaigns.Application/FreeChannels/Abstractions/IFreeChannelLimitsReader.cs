using TaxVision.Campaigns.Domain.FreeChannels;

namespace TaxVision.Campaigns.Application.FreeChannels.Abstractions;

/// <summary>
/// Puerto de lectura de la política vigente, con caché local corta. Sin fila, los valores aprobados. Un cambio la
/// invalida en esta instancia; las demás la toman al vencer la caché.
/// </summary>
public interface IFreeChannelLimitsReader
{
    Task<FreeChannelLimits> GetAsync(CancellationToken ct);

    void Invalidate();
}
