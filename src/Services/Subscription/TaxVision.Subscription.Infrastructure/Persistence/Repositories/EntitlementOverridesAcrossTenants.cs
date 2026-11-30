using Microsoft.EntityFrameworkCore;
using TaxVision.Subscription.Application.Entitlements;
using TaxVision.Subscription.Domain.Entitlements;

namespace TaxVision.Subscription.Infrastructure.Persistence.Repositories;

// Cruza oficinas a propósito (IgnoreQueryFilters): solo lo usa la consola de plataforma.
public sealed class EntitlementOverridesAcrossTenants(SubscriptionDbContext db) : IEntitlementOverridesAcrossTenants
{
    public async Task<IReadOnlyList<TenantEntitlementOverride>> ListWithoutExpiryAsync(
        int take,
        CancellationToken ct = default
    ) =>
        await db
            .TenantEntitlementOverrides.AsNoTracking()
            .IgnoreQueryFilters()
            .Where(item => item.ExpiresAtUtc == null)
            .OrderBy(item => item.CreatedAtUtc)
            .Take(take)
            .ToListAsync(ct);
}
