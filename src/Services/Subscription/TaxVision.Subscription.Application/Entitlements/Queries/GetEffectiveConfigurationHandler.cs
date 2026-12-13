using BuildingBlocks.Entitlements;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using TaxVision.Subscription.Application.Abstractions;
using TaxVision.Subscription.Application.AddOns.Queries;
using TaxVision.Subscription.Application.Common;
using TaxVision.Subscription.Application.Platform;
using TaxVision.Subscription.Application.Quotas;
using TaxVision.Subscription.Domain.AddOns;
using TaxVision.Subscription.Domain.Catalog;
using TaxVision.Subscription.Domain.Entitlements;
using TaxVision.Subscription.Domain.Plans;
using TaxVision.Subscription.Domain.Subscriptions;
using Wolverine;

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
        ICapabilityAvailabilityRepository capabilities,
        IQuotaEnforcementModeRepository quotaModes,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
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
            ct,
            capabilities: capabilities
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
            await ActiveAddOnsAsync(query.TenantId, tenantAddOns, addOnDefinitions, ct),
            await ListQuotaEnforcementModesHandler.ModesByKeyAsync(quotaModes, ct),
            ModuleLabels(await modules.GetAllAsync(ct))
        );

        // Lectura sensible de una oficina: se registra por outbox.
        var operatorAudit = SubscriptionOperatorAudit.Build(
            query.Operator,
            SubscriptionOperatorAudit.EffectiveConfigurationViewed,
            nameof(TenantEntitlementSnapshot),
            query.TenantId.ToString(),
            targetTenantId: query.TenantId,
            after: new { planCode = snapshot.Value.PlanCode },
            sensitiveRead: true
        );
        if (operatorAudit.IsFailure)
            return Result.Failure<EffectiveConfigurationResponse>(operatorAudit.Error);
        if (operatorAudit.Value is not null)
        {
            await unitOfWork.SaveChangesAsync(ct);
            await bus.PublishAsync(operatorAudit.Value);
        }

        var subscription = await subscriptions.GetByTenantIdAsync(query.TenantId, ct);
        var nowUtc = DateTime.UtcNow;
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
                    .ToArray(),
                subscription?.BillingHeldAtUtc,
                subscription?.BillingHoldReleasedAtUtc,
                subscription?.Version ?? 0,
                subscription?.CurrentPeriodStartUtc,
                subscription?.CurrentPeriodEndUtc,
                subscription?.BillingCycle.ToString(),
                subscription?.CancelAtPeriodEnd ?? false,
                subscription is null ? null : PendingChangeOf(subscription),
                subscription?.ActiveDiscount(nowUtc) is { } discount ? DiscountOf(discount) : null,
                await ScheduledMigrationsAsync(query.TenantId, subscription, seats, tenantAddOns, ct)
            )
        );
    }

    private static EffectivePendingChangeResponse? PendingChangeOf(TenantSubscription subscription)
    {
        if (
            subscription.PlanChangeRequests.FirstOrDefault(r => r.Status == PlanChangeRequestStatus.AwaitingPayment) is
            { } upgrade
        )
            return new("Upgrade", upgrade.ToPlanCode, upgrade.ToBillingCycle?.ToString(), upgrade.RequestedAtUtc, null);

        return
            subscription.PendingDowngrades.FirstOrDefault(d => d.Status == PendingDowngradeStatus.Scheduled)
                is { } downgrade
            ? new(
                "Downgrade",
                downgrade.ToPlanCode,
                downgrade.ToBillingCycle?.ToString(),
                downgrade.RequestedAtUtc,
                downgrade.EffectiveAtUtc
            )
            : null;
    }

    private static EffectiveDiscountResponse DiscountOf(SubscriptionDiscount discount) =>
        new(
            discount.Source.ToString(),
            discount.PercentBasisPoints,
            discount.AmountCents,
            discount.Currency,
            discount.Duration.ToString(),
            discount.EndsAtUtc
        );

    // Edición agendada de la suscripción y precios agendados de asientos y add-ons.
    private static async Task<IReadOnlyList<EffectiveScheduledMigrationResponse>> ScheduledMigrationsAsync(
        Guid tenantId,
        TenantSubscription? subscription,
        ISubscriptionSeatRepository seats,
        ITenantAddOnRepository tenantAddOns,
        CancellationToken ct
    )
    {
        var scheduled = new List<EffectiveScheduledMigrationResponse>();
        if (subscription?.ScheduledVersionId is not null)
            scheduled.Add(
                new(
                    "PlanVersion",
                    subscription.ScheduledByMigrationId,
                    subscription.ScheduledVersionId,
                    subscription.ScheduledVersionAtUtc
                )
            );
        foreach (
            var seat in (await seats.GetByTenantIdAsync(tenantId, ct)).Where(s => s.ScheduledPriceEditionId is not null)
        )
            scheduled.Add(new("SeatPrice", seat.ScheduledPriceMigrationId, seat.Id, seat.ScheduledPriceAtUtc));
        foreach (
            var addOn in (await tenantAddOns.GetByTenantIdAsync(tenantId, ct)).Where(a =>
                a.ScheduledPriceEditionId is not null
            )
        )
            scheduled.Add(new("AddOnPrice", addOn.ScheduledPriceMigrationId, addOn.Id, addOn.ScheduledPriceAtUtc));
        return scheduled;
    }

    private sealed record ActiveAddOn(TenantAddOn Owned, AddOnDefinition Definition);

    private sealed record Layers(
        IReadOnlyDictionary<string, string> Plan,
        IReadOnlyDictionary<string, TenantEntitlementOverride> Overrides,
        IReadOnlyList<ActiveAddOn> AddOns,
        IReadOnlyDictionary<string, Domain.Quotas.QuotaEnforcementState> QuotaModes,
        IReadOnlyDictionary<string, EntitlementLabels> Modules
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
                source,
                QuotaModes.TryGetValue(key, out var mode) ? mode.ToString() : null,
                CapabilityOf(key, descriptor)
            );
        }

        private EffectiveCapabilityResponse? CapabilityOf(string key, EntitlementKeyDescriptor? descriptor)
        {
            if (descriptor is not null)
                return new(
                    descriptor.ValueType.ToString(),
                    descriptor.OwnerContext,
                    descriptor.Labels,
                    descriptor.AllowsUnlimited
                );
            return Modules.TryGetValue(key, out var labels)
                ? new(nameof(EntitlementDataType.Bool), "Subscription", labels, AllowsUnlimited: false)
                : null;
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

    // Textos en/es de cada módulo por su clave; sin textos propios, el nombre y la descripción del catálogo.
    private static IReadOnlyDictionary<string, EntitlementLabels> ModuleLabels(IReadOnlyList<Module> modules) =>
        modules.ToDictionary(
            module => EntitlementKeyRegistry.ModulePrefix + module.Code,
            module =>
                module.Labels is { } labels
                    ? new EntitlementLabels(
                        new EntitlementLabel(labels.EnName, labels.EnDescription),
                        new EntitlementLabel(labels.EsName, labels.EsDescription)
                    )
                    : new EntitlementLabels(
                        new EntitlementLabel(module.Name, module.Description),
                        new EntitlementLabel(module.Name, module.Description)
                    ),
            StringComparer.Ordinal
        );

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
            // D-89 (PW-25): el cancelado sirve hasta el fin de lo pagado.
            var owned in (await tenantAddOns.GetByTenantIdAsync(tenantId, ct)).Where(a =>
                a.GrantsAccess(DateTime.UtcNow)
            )
        )
            if (await addOnDefinitions.GetByIdAsync(owned.AddOnDefinitionId, ct) is { } definition)
                active.Add(new ActiveAddOn(owned, definition));
        return active;
    }
}
