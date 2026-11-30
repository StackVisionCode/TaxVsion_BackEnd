using TaxVision.Subscription.Domain.Entitlements;

namespace TaxVision.Subscription.Application.Entitlements;

/// <summary>Excepciones de todas las oficinas. Cruza tenants a propósito: solo la consola de plataforma (F11).</summary>
public interface IEntitlementOverridesAcrossTenants
{
    /// <summary>Las que no vencen nunca, las más viejas primero.</summary>
    Task<IReadOnlyList<TenantEntitlementOverride>> ListWithoutExpiryAsync(int take, CancellationToken ct = default);
}
