using BuildingBlocks.Results;
using TaxVision.Subscription.Application.Abstractions;
using TaxVision.Subscription.Application.AddOns;
using TaxVision.Subscription.Application.Catalog.Labels;
using TaxVision.Subscription.Application.Common;
using TaxVision.Subscription.Domain.AddOns;
using TaxVision.Subscription.Domain.Catalog;
using TaxVision.Subscription.Domain.Entitlements;
using TaxVision.Subscription.Domain.ValueObjects;

namespace TaxVision.Subscription.Application.AddOns.Queries;

public static class GetAvailableAddOnsForTenantHandler
{
    public static async Task<Result<IReadOnlyList<AvailableAddOnResponse>>> Handle(
        GetAvailableAddOnsForTenantQuery query,
        ISubscriptionRepository subscriptions,
        IPlanRepository plans,
        IModuleRepository modules,
        IAddOnDefinitionRepository addOnDefinitions,
        ITenantAddOnRepository tenantAddOns,
        ITenantEntitlementOverrideRepository overrides,
        ICapabilityAvailabilityRepository capabilities,
        CancellationToken ct
    )
    {
        var subscription = await subscriptions.GetByTenantIdAsync(query.TenantId, ct);
        if (subscription is null)
            return Fail("Subscription.NotFound", "Subscription does not exist.");

        var plan = await plans.GetByIdAsync(subscription.PlanId, ct);
        if (plan is null)
            return Fail("Plan.NotFound", "Plan does not exist.");

        // Misma regla que la foto de derechos: edición contratada + módulos base.
        var version = PlanPricing.FindVersion(plan, subscription.PlanVersionId);
        if (version is null)
            return Fail("Plan.ContractedVersionNotFound", "The contracted plan edition does not exist.");

        var catalog = await modules.GetAllAsync(ct);
        var enabled = ContractedEntitlementPolicy.EnabledModules(version, catalog);
        var values = EditionValues.Of(version, catalog);
        if (enabled.IsFailure || values.IsFailure)
            return Fail(enabled.IsFailure ? enabled.Error : values.Error);

        var definitions = await addOnDefinitions.GetPublishedAsync(ct);
        var effective = await TenantEligibilityValues.OfAsync(
            values.Value,
            query.TenantId,
            await tenantAddOns.GetByTenantIdAsync(query.TenantId, ct),
            overrides,
            addOnDefinitions,
            DateTime.UtcNow,
            ct
        );
        // D-3: lo que solo da algo en pausa sale de la tienda; un paquete sigue con esa parte "Coming soon".
        var paused = await capabilities.GetPausedKeysAsync(ct);
        var onSale = definitions.Where(definition => !definition.IsFullyPausedBy(paused)).ToList();
        IEnumerable<AvailableAddOnResponse> response =
        [
            .. ModuleAddOns(catalog, enabled.Value, onSale, paused),
            .. CatalogAddOns(onSale, catalog, enabled.Value, effective, paused),
        ];

        return Result.Success<IReadOnlyList<AvailableAddOnResponse>>(
            response
                .OrderBy(addOn => addOn.Category)
                .ThenBy(addOn => addOn.SortOrder)
                .ThenBy(addOn => addOn.Name)
                .ToArray()
        );
    }

    private static IEnumerable<AvailableAddOnResponse> ModuleAddOns(
        IReadOnlyCollection<Module> catalog,
        IReadOnlyList<string> enabledModules,
        IReadOnlyList<AddOnDefinition> definitions,
        IReadOnlySet<string> paused
    )
    {
        var included = enabledModules.ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (
            var module in catalog.Where(module =>
                module.IsSellableAsAddon && !included.Contains(module.Code) && !paused.Contains("module." + module.Code)
            )
        )
        {
            var shadow = definitions.FirstOrDefault(definition => definition.Code.Value == module.AddOnCode);
            yield return new AvailableAddOnResponse(
                module.AddOnCode,
                module.Name,
                module.Description,
                "module",
                module.AddonPriceMonthlyUsd,
                module.AddonPriceYearlyUsd,
                null,
                [module.Code],
                shadow is null ? null : AddOnGrants.Of(shadow),
                CatalogLabels.Of(module)
            );
        }
    }

    // F8: add-ons de cuota y de feature, salvo los que la oficina ya tiene cubiertos o los que no tienen su módulo.
    private static IEnumerable<AvailableAddOnResponse> CatalogAddOns(
        IReadOnlyList<AddOnDefinition> definitions,
        IReadOnlyCollection<Module> catalog,
        IReadOnlyList<string> enabledModules,
        IReadOnlyDictionary<string, string> values,
        IReadOnlySet<string> paused
    ) =>
        definitions
            .Where(definition => IsSoldAlone(definition))
            .Where(definition => !AddOnEligibilityRules.IsIncludedInEdition(definition, enabledModules, values))
            .Where(definition => AddOnEligibilityRules.MissingPrerequisite(definition, values) is null)
            .Select(definition => new AvailableAddOnResponse(
                definition.Code.Value,
                definition.Name,
                definition.Description,
                definition.Category,
                Price(definition, BillingCycle.Monthly),
                Price(definition, BillingCycle.Yearly),
                definition.MutexGroup,
                [],
                AddOnGrants.Of(definition),
                CatalogLabels.Of(definition, catalog),
                definition.StacksByUnit,
                definition.MaxQuantityPerPurchase,
                definition.DisplayCategory ?? definition.Category,
                definition.SortOrder,
                definition.PausedCapabilities(paused)
            ));

    private static bool IsSoldAlone(AddOnDefinition definition) =>
        string.Equals(definition.Category, "quota", StringComparison.OrdinalIgnoreCase)
        || string.Equals(definition.Category, "feature", StringComparison.OrdinalIgnoreCase);

    private static decimal? Price(AddOnDefinition definition, BillingCycle cycle)
    {
        var price = definition.ResolveUnitPrice(cycle, 1);
        return price.IsSuccess ? price.Value.Amount : null;
    }

    private static Result<IReadOnlyList<AvailableAddOnResponse>> Fail(string code, string message) =>
        Fail(new Error(code, message));

    private static Result<IReadOnlyList<AvailableAddOnResponse>> Fail(Error error) =>
        Result.Failure<IReadOnlyList<AvailableAddOnResponse>>(error);
}
