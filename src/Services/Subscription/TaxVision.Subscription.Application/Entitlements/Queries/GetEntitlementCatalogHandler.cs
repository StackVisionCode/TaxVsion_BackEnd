using BuildingBlocks.Entitlements;
using BuildingBlocks.Results;

namespace TaxVision.Subscription.Application.Entitlements.Queries;

/// <summary>Lee el registro tipado de claves; es código, no base: no hace falta caché.</summary>
public static class GetEntitlementCatalogHandler
{
    public static Result<IReadOnlyList<EntitlementCatalogEntryResponse>> Handle(GetEntitlementCatalogQuery query) =>
        Result.Success<IReadOnlyList<EntitlementCatalogEntryResponse>>(
            EntitlementKeyRegistry
                .All.Select(descriptor => query.IncludeTechnical ? WithTechnical(descriptor) : Public(descriptor))
                .ToList()
        );

    private static EntitlementCatalogEntryResponse Public(EntitlementKeyDescriptor descriptor) =>
        new(
            descriptor.Key,
            descriptor.Kind.ToString(),
            descriptor.ValueType.ToString(),
            descriptor.Unit,
            descriptor.Period.ToString(),
            descriptor.AllowsUnlimited,
            descriptor.Labels
        );

    private static EntitlementCatalogEntryResponse WithTechnical(EntitlementKeyDescriptor descriptor) =>
        Public(descriptor) with
        {
            TechnicalMin = descriptor.TechnicalMin,
            TechnicalMax = descriptor.TechnicalMax,
            AddOnRule = descriptor.AddOnRule.ToString(),
            OverrideRule = descriptor.OverrideRule.ToString(),
            OwnerContext = descriptor.OwnerContext,
            FailureMode = descriptor.FailureMode.ToString(),
            Billable = descriptor.Billable,
        };
}
