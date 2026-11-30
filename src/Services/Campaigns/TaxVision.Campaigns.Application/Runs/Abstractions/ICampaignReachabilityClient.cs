using TaxVision.Campaigns.Domain.Campaigns;

namespace TaxVision.Campaigns.Application.Runs.Abstractions;

/// <summary>
/// Puerto a Notification (M2M): a qué clientes de la oficina les llegaría Push e In-App y, si no, por qué. Pide en
/// lotes de 500. Nunca lanza: si Notification no responde, el resultado sale incompleto.
/// </summary>
public interface ICampaignReachabilityClient
{
    Task<CampaignReachabilityLookup> GetAsync(
        Guid tenantId,
        IReadOnlyCollection<Guid> customerIds,
        CampaignPurpose? purpose,
        int deviceMaxIdleDays,
        CancellationToken ct
    );
}
