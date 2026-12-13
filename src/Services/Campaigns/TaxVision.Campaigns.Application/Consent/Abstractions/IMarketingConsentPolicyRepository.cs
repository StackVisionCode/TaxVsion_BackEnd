using TaxVision.Campaigns.Domain.Consent;

namespace TaxVision.Campaigns.Application.Consent.Abstractions;

/// <summary>La única fila de la política de consentimiento y su historial.</summary>
public interface IMarketingConsentPolicyRepository
{
    /// <summary>La política para cambiarla. Null si nunca se cambió (rigen los valores por defecto).</summary>
    Task<MarketingConsentPolicy?> GetAsync(CancellationToken ct);

    /// <summary>Solo los valores vigentes, sin seguimiento; sin fila, los de por defecto.</summary>
    Task<MarketingConsentRules> GetRulesAsync(CancellationToken ct);

    /// <summary>Últimos cambios, lo más nuevo primero.</summary>
    Task<IReadOnlyList<MarketingConsentPolicyChange>> ListChangesAsync(int take, CancellationToken ct);

    Task AddAsync(MarketingConsentPolicy policy, CancellationToken ct);
}
