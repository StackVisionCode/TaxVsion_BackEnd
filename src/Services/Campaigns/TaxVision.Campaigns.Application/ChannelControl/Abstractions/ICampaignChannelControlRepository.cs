using TaxVision.Campaigns.Domain.Campaigns;
using TaxVision.Campaigns.Domain.ChannelControl;

namespace TaxVision.Campaigns.Application.ChannelControl.Abstractions;

public interface ICampaignChannelControlRepository
{
    /// <summary>El control de la oficina y el canal, sin historial. Null si nunca se restringió.</summary>
    Task<CampaignChannelControl?> GetAsync(Guid tenantId, CampaignChannel channel, CancellationToken ct);

    /// <summary>Igual, con las últimas transiciones del historial (consulta de plataforma).</summary>
    Task<CampaignChannelControl?> GetWithHistoryAsync(Guid tenantId, CampaignChannel channel, CancellationToken ct);

    Task<IReadOnlyList<CampaignChannelControl>> ListAsync(Guid tenantId, CancellationToken ct);

    /// <summary>
    /// V2-F8-L08: controles de todas las oficinas con una restricción guardada (temporal, suspensión o apagado), sin
    /// historial. La vigencia de la temporal la decide quien llama con la hora.
    /// </summary>
    Task<IReadOnlyList<CampaignChannelControl>> ListRestrictedAsync(CancellationToken ct);

    Task AddAsync(CampaignChannelControl control, CancellationToken ct);
}
