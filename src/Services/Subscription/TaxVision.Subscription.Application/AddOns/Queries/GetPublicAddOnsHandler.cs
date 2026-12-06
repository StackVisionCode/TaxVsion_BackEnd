using BuildingBlocks.Results;
using TaxVision.Subscription.Application.Abstractions;
using TaxVision.Subscription.Application.Catalog.Labels;
using TaxVision.Subscription.Application.Common;
using TaxVision.Subscription.Domain.AddOns;
using TaxVision.Subscription.Domain.Catalog;
using TaxVision.Subscription.Domain.Entitlements;
using TaxVision.Subscription.Domain.ValueObjects;

namespace TaxVision.Subscription.Application.AddOns.Queries;

/// <summary>
/// Solo add-ons publicados, con precio, que se pueden comprar sobre algún plan a la venta (no los cubre su edición
/// publicada y tienen el módulo que usan). Lee solo el catálogo: ningún dato de oficinas.
/// </summary>
public static class GetPublicAddOnsHandler
{
    public static async Task<Result<IReadOnlyList<PublicAddOnResponse>>> Handle(
        GetPublicAddOnsQuery query,
        IPlanRepository plans,
        IModuleRepository modules,
        IAddOnDefinitionRepository addOnDefinitions,
        ICapabilityAvailabilityRepository capabilities,
        CancellationToken ct
    )
    {
        var catalog = await modules.GetAllAsync(ct);
        var editions = OnSaleEditions(await plans.GetOnSaleAsync(ct), catalog);
        var paused = await capabilities.GetPausedKeysAsync(ct);
        var response = new List<PublicAddOnResponse>();
        foreach (var definition in await addOnDefinitions.GetPublishedAsync(ct))
        {
            // D-3: lo que solo da algo en pausa no se vende.
            if (definition.IsFullyPausedBy(paused))
                continue;
            var mapped = Map(definition, editions, catalog, paused);
            if (mapped is not null)
                response.Add(mapped);
        }

        return Result.Success<IReadOnlyList<PublicAddOnResponse>>(
            response.OrderBy(addOn => addOn.Category).ThenBy(addOn => addOn.Code, StringComparer.Ordinal).ToArray()
        );
    }

    private sealed record Edition(
        string PlanCode,
        IReadOnlyList<string> Modules,
        IReadOnlyDictionary<string, string> Values
    );

    private static List<Edition> OnSaleEditions(
        IReadOnlyList<Domain.Plans.SubscriptionPlan> onSale,
        IReadOnlyCollection<Module> catalog
    )
    {
        var editions = new List<Edition>();
        foreach (var plan in onSale)
        {
            var version = plan.GetPublishedVersion();
            if (version is null)
                continue;
            var enabled = ContractedEntitlementPolicy.EnabledModules(version, catalog);
            var values = EditionValues.Of(version, catalog);
            if (enabled.IsSuccess && values.IsSuccess)
                editions.Add(new Edition(plan.Code.Value, enabled.Value, values.Value));
        }

        return editions;
    }

    private static PublicAddOnResponse? Map(
        AddOnDefinition definition,
        List<Edition> editions,
        IReadOnlyCollection<Module> catalog,
        IReadOnlySet<string> paused
    )
    {
        var monthly = definition.ResolveUnitPrice(BillingCycle.Monthly, 1);
        if (monthly.IsFailure || !IsSellable(definition, catalog))
            return null;

        var included = editions
            .Where(edition => AddOnEligibilityRules.IsIncludedInEdition(definition, edition.Modules, edition.Values))
            .Select(edition => edition.PlanCode)
            .ToArray();
        var purchasable = editions
            .Where(edition => !included.Contains(edition.PlanCode))
            .Where(edition => AddOnEligibilityRules.MissingPrerequisite(definition, edition.Values) is null)
            .Select(edition => edition.PlanCode)
            .ToArray();
        if (purchasable.Length == 0)
            return null;

        var yearly = definition.ResolveUnitPrice(BillingCycle.Yearly, 1);
        return new PublicAddOnResponse(
            definition.Code.Value,
            definition.Category,
            CatalogLabels.Of(definition, catalog),
            monthly.Value.Amount,
            yearly.IsSuccess ? yearly.Value.Amount : null,
            definition.AllowMultipleInstances,
            definition.MutexGroup,
            AddOnGrants.Of(definition),
            purchasable,
            included,
            definition.PausedCapabilities(paused)
        );
    }

    // Un add-on de módulo solo se vende si su módulo sigue vendible.
    private static bool IsSellable(AddOnDefinition definition, IReadOnlyCollection<Module> catalog) =>
        !string.Equals(definition.Category, "module", StringComparison.OrdinalIgnoreCase)
        || catalog.Any(module => module.IsSellableAsAddon && module.AddOnCode == definition.Code.Value);
}
