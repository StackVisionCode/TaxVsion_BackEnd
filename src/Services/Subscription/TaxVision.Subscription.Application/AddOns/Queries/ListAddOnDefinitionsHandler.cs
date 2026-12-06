using BuildingBlocks.Results;
using TaxVision.Subscription.Application.Abstractions;
using TaxVision.Subscription.Application.Catalog.Labels;
using TaxVision.Subscription.Domain.AddOns;
using TaxVision.Subscription.Domain.ValueObjects;

namespace TaxVision.Subscription.Application.AddOns.Queries;

/// <summary>Catálogo completo de add-ons (borradores, publicados y retirados) con estado, precio y lo que conceden.</summary>
public static class ListAddOnDefinitionsHandler
{
    public static async Task<Result<IReadOnlyList<AddOnDefinitionAdminResponse>>> Handle(
        ListAddOnDefinitionsQuery query,
        IAddOnDefinitionRepository addOnDefinitions,
        IModuleRepository modules,
        CancellationToken ct
    )
    {
        var catalog = await modules.GetAllAsync(ct);
        var definitions = await addOnDefinitions.GetAllAsync(ct);
        return Result.Success<IReadOnlyList<AddOnDefinitionAdminResponse>>(
            definitions
                .OrderBy(definition => definition.Category)
                .ThenBy(definition => definition.SortOrder)
                .ThenBy(definition => definition.Code.Value, StringComparer.Ordinal)
                .Select(definition => ToAdminResponse(definition, catalog))
                .ToArray()
        );
    }

    /// <summary>La fila de administración de un add-on; la comparten el listado y el detalle.</summary>
    public static AddOnDefinitionAdminResponse ToAdminResponse(
        AddOnDefinition definition,
        IReadOnlyList<TaxVision.Subscription.Domain.Catalog.Module> catalog
    ) =>
        new(
            definition.Id,
            definition.Code.Value,
            definition.Name,
            definition.Category,
            definition.Status.ToString(),
            definition.AllowMultipleInstances,
            definition.MutexGroup,
            Price(definition, BillingCycle.Monthly),
            Price(definition, BillingCycle.Yearly),
            definition.PriceVersion,
            AddOnGrants.Of(definition),
            CatalogLabels.Of(definition, catalog),
            definition.MaxQuantityPerPurchase,
            definition.DisplayCategory ?? definition.Category,
            definition.SortOrder,
            new AddOnPrerequisitesResponse(definition.Prerequisites.AllOf, definition.Prerequisites.AnyOf)
        );

    private static decimal? Price(AddOnDefinition definition, BillingCycle cycle)
    {
        var price = definition.ResolveUnitPrice(cycle, 1);
        return price.IsSuccess ? price.Value.Amount : null;
    }
}
