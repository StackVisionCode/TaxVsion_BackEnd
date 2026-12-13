using TaxVision.Subscription.Application.Abstractions;
using TaxVision.Subscription.Application.Common;
using TaxVision.Subscription.Application.Entitlements;
using TaxVision.Subscription.Domain.AddOns;
using TaxVision.Subscription.Domain.Entitlements;

namespace TaxVision.Subscription.Application.Usage;

/// <summary>
/// Mismas capas que la foto (<see cref="EntitlementSnapshotBuilder"/>), separadas: la edición contratada por un
/// lado y los add-ons activos combinados por otro. Más los add-ons de cuota publicados que amplían cada clave.
/// </summary>
public sealed class UsageCommercialDetailReader(
    ISubscriptionRepository subscriptions,
    IPlanRepository plans,
    IModuleRepository modules,
    ITenantAddOnRepository tenantAddOns,
    IAddOnDefinitionRepository addOnDefinitions
) : IUsageCommercialDetailReader
{
    private const string QuotaCategory = "quota";

    public async Task<IReadOnlyDictionary<string, UsageCommercialDetail>> ReadAsync(
        Guid tenantId,
        CancellationToken ct = default
    )
    {
        var planValues = await PlanValuesAsync(tenantId, ct);
        if (planValues is null)
            return new Dictionary<string, UsageCommercialDetail>();

        var addOnValues = await AddOnValuesAsync(tenantId, ct);
        var purchasable = await PurchasableAsync(ct);
        return planValues
            .Keys.Union(addOnValues.Keys)
            .Union(purchasable.Keys)
            .ToDictionary(
                key => key,
                key => new UsageCommercialDetail(
                    planValues.GetValueOrDefault(key),
                    addOnValues.GetValueOrDefault(key),
                    purchasable.GetValueOrDefault(key) ?? []
                ),
                StringComparer.Ordinal
            );
    }

    // Valor de la edición contratada, con acceso: lo que la oficina compró, aunque hoy esté suspendida.
    private async Task<IReadOnlyDictionary<string, string>?> PlanValuesAsync(Guid tenantId, CancellationToken ct)
    {
        var subscription = await subscriptions.GetByTenantIdAsync(tenantId, ct);
        if (subscription is null)
            return null;

        var version = PlanPricing.FindVersion(
            await plans.GetByIdAsync(subscription.PlanId, ct),
            subscription.PlanVersionId
        );
        if (version is null)
            return new Dictionary<string, string>();

        var entries = ContractedEntitlementPolicy.BaseEntries(
            version,
            await modules.GetAllAsync(ct),
            grantsAccess: true
        );
        return entries.IsFailure
            ? new Dictionary<string, string>()
            : entries.Value.ToDictionary(e => e.Key, e => e.Value.Value, StringComparer.Ordinal);
    }

    private async Task<IReadOnlyDictionary<string, string>> AddOnValuesAsync(Guid tenantId, CancellationToken ct)
    {
        var merged = new Dictionary<string, EntitlementEntry>(StringComparer.Ordinal);
        foreach (var addOn in await tenantAddOns.GetByTenantIdAsync(tenantId, ct))
        {
            // D-89 (PW-25): el cancelado sirve hasta el fin de lo pagado.
            if (!addOn.GrantsAccess(DateTime.UtcNow))
                continue;
            var definition = await addOnDefinitions.GetByIdAsync(addOn.AddOnDefinitionId, ct);
            foreach (var entitlement in definition?.Entitlements ?? [])
            {
                merged.TryGetValue(entitlement.Key.Value, out var existing);
                merged[entitlement.Key.Value] = EntitlementMerger.MergeAddOnValue(
                    existing,
                    entitlement.Key,
                    entitlement.ValueType,
                    entitlement.Value,
                    entitlement.MergeStrategy
                );
            }
        }

        return merged.ToDictionary(e => e.Key, e => e.Value.Value, StringComparer.Ordinal);
    }

    private async Task<IReadOnlyDictionary<string, IReadOnlyList<string>>> PurchasableAsync(CancellationToken ct)
    {
        var published = await addOnDefinitions.GetPublishedAsync(ct);
        return published
            .Where(d => string.Equals(d.Category, QuotaCategory, StringComparison.OrdinalIgnoreCase))
            .SelectMany(d => d.Entitlements.Select(e => (Key: e.Key.Value, Code: d.Code.Value)))
            .GroupBy(x => x.Key, StringComparer.Ordinal)
            .ToDictionary(
                g => g.Key,
                g => (IReadOnlyList<string>)g.Select(x => x.Code).Distinct().Order(StringComparer.Ordinal).ToArray(),
                StringComparer.Ordinal
            );
    }
}
