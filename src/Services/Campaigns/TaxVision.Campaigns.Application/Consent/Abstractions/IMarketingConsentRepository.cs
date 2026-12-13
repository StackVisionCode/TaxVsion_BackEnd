using TaxVision.Campaigns.Domain.Campaigns;
using TaxVision.Campaigns.Domain.Consent;

namespace TaxVision.Campaigns.Application.Consent.Abstractions;

/// <summary>CA-04: pruebas de consentimiento de marketing (solo se agregan).</summary>
public interface IMarketingConsentRepository
{
    Task AddRangeAsync(IEnumerable<MarketingConsent> consents, CancellationToken ct);

    /// <summary>De los destinos dados, los que tienen al menos una prueba del canal en la oficina.</summary>
    Task<IReadOnlySet<string>> ListProvenDestinationsAsync(
        Guid tenantId,
        CampaignChannel channel,
        IReadOnlyCollection<string> destinations,
        CancellationToken ct
    );

    /// <summary>PB-13: de los teléfonos dados, los que se dieron de baja del SMS de campañas (su contacto).</summary>
    Task<IReadOnlySet<string>> ListSmsOptedOutDestinationsAsync(
        Guid tenantId,
        IReadOnlyCollection<string> phones,
        CancellationToken ct
    );

    /// <summary>Pruebas de un contacto, la más nueva primero.</summary>
    Task<IReadOnlyList<MarketingConsent>> ListForContactAsync(Guid tenantId, Guid contactId, CancellationToken ct);
}
