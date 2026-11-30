using BuildingBlocks.Entitlements;
using BuildingBlocks.Results;
using TaxVision.Subscription.Application.Abstractions;
using TaxVision.Subscription.Application.AddOns.Queries;
using TaxVision.Subscription.Application.Common;
using TaxVision.Subscription.Domain.AddOns;
using TaxVision.Subscription.Domain.Entitlements;
using TaxVision.Subscription.Domain.Plans;

namespace TaxVision.Subscription.Application.Entitlements.Queries;

/// <summary>
/// Explica la foto por capas. El valor efectivo sale de <see cref="EntitlementSnapshotBuilder"/>, el mismo cálculo que
/// la foto, así que nunca se desvía; las capas se leen de la edición, las excepciones y los add-ons. Solo lee.
/// </summary>
public static class GetEffectiveConfigurationHandler
{
    private static readonly IReadOnlyDictionary<string, string> PlatformDefaults =
        EntitlementKeyCatalog.PlatformDefaults.ToDictionary(
            seed => seed.Key,
            seed => seed.DefaultValue,
            StringComparer.Ordinal
        );

    public static async Task<Result<EffectiveConfigurationResponse>> Handle(
        GetEffectiveConfigurationQuery query,
        ISubscriptionRepository subscriptions,
        IPlanRepository plans,
        IModuleRepository modules,
        ISubscriptionSeatRepository seats,
        ITenantAddOnRepository tenantAddOns,
        IAddOnDefinitionRepository addOnDefinitions,
        ITenantEntitlementOverrideRepository overrides,
        ITenantEntitlementSnapshotRepository snapshots,
        CancellationToken ct
    )
    {
        var snapshot = await EntitlementSnapshotBuilder.BuildAsync(
            query.TenantId,
            subscriptions,
            plans,
            modules,
            seats,
            tenantAddOns,
            addOnDefinitions,
            overrides,
            snapshots,
            ct
        );
        if (snapshot.IsFailure)
            return Result.Failure<EffectiveConfigurationResponse>(snapshot.Error);

        var version = PlanPricing.FindVersion(
            await plans.GetByCodeAsync(snapshot.Value.PlanCode, ct),
            snapshot.Value.PlanVersionId
        )!;
        var layers = new Layers(
            ExplicitValues(version),
            (await overrides.GetByTenantIdAsync(query.TenantId, ct)).ToDictionary(
                item => item.Key,
                StringComparer.Ordinal
            ),
            await ActiveAddOnsAsync(query.TenantId, tenantAddOns, addOnDefinitions, ct)
        );
        return Result.Success(
            new EffectiveConfigurationResponse(
                query.TenantId,
                snapshot.Value.PlanCode,
                version.Id,
                version.VersionNumber,
                snapshot.Value.SubscriptionStatus,
                snapshot
                    .Value.Entries.OrderBy(entry => entry.Key.Value, StringComparer.Ordinal)
                    .Select(layers.Explain)
                    .ToArray()
            )
        );
    }

    private sealed record ActiveAddOn(TenantAddOn Owned, AddOnDefinition Definition);

    private sealed record Layers(
        IReadOnlyDictionary<string, string> Plan,
        IReadOnlyDictionary<string, TenantEntitlementOverride> Overrides,
        IReadOnlyList<ActiveAddOn> AddOns
    )
    {
        public EffectiveConfigurationEntryResponse Explain(EntitlementEntry entry)
        {
            var key = entry.Key.Value;
            var descriptor = EntitlementKeyRegistry.Find(key);
            var platform = PlatformDefaults.GetValueOrDefault(key);
            var plan = Plan.GetValueOrDefault(key);
            var source =
                entry.Source == EntitlementSource.Plan && plan is null && platform is not null
                    ? "Platform"
                    : entry.Source.ToString();
            return new EffectiveConfigurationEntryResponse(
                key,
                descriptor?.Kind.ToString() ?? EntitlementKind.Feature.ToString(),
                descriptor?.Unit,
                (descriptor?.Period ?? EntitlementPeriod.None).ToString(),
                platform,
                plan,
                Overrides.TryGetValue(key, out var item) ? OverrideOf(item) : null,
                AddOnsGranting(key),
                entry.Value,
                descriptor?.TechnicalMax,
                source
            );
        }

        private IReadOnlyList<EffectiveAddOnResponse> AddOnsGranting(string key) =>
            AddOns
                .SelectMany(active =>
                    AddOnGrants
                        .Of(active.Definition)
                        .Where(grant => grant.Key == key)
                        .Select(grant => new EffectiveAddOnResponse(
                            active.Definition.Code.Value,
                            active.Definition.Name,
                            active.Owned.Quantity,
                            grant.Amount,
                            grant.MergeStrategy
                        ))
                )
                .ToArray();
    }

    private static EffectiveOverrideResponse OverrideOf(TenantEntitlementOverride item) =>
        new(
            item.Value,
            item.Reason,
            item.CreatedBy,
            item.CreatedAtUtc,
            item.ExpiresAtUtc,
            item.IsInForceAt(DateTime.UtcNow)
        );

    // Lo que la edición contratada define de forma explícita (claves y features).
    private static IReadOnlyDictionary<string, string> ExplicitValues(SubscriptionPlanVersion version)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var entitlement in version.Entitlements)
            values[entitlement.Key.Value] = entitlement.DefaultValue;
        foreach (var feature in version.Features)
            values[feature.FeatureKey.Value] = feature.DefaultEnabled.ToString();
        return values;
    }

    private static async Task<IReadOnlyList<ActiveAddOn>> ActiveAddOnsAsync(
        Guid tenantId,
        ITenantAddOnRepository tenantAddOns,
        IAddOnDefinitionRepository addOnDefinitions,
        CancellationToken ct
    )
    {
        var active = new List<ActiveAddOn>();
        foreach (
            var owned in (await tenantAddOns.GetByTenantIdAsync(tenantId, ct)).Where(a =>
                a.Status == AddOnStatus.Active
            )
        )
            if (await addOnDefinitions.GetByIdAsync(owned.AddOnDefinitionId, ct) is { } definition)
                active.Add(new ActiveAddOn(owned, definition));
        return active;
    }
}
