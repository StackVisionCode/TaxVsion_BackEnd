namespace TaxVision.Subscription.Domain.AddOns;

/// <summary>
/// Features que concede el add-on de un módulo además del propio módulo. APP-005: Mileage solo se usa desde la app del
/// cliente, así que su add-on concede también <c>access.client_mobile</c>.
/// </summary>
public static class ModuleAddOnGrants
{
    public static IReadOnlyList<string> ExtraFeaturesFor(string moduleCode) =>
        moduleCode switch
        {
            "mileage" => ["access.client_mobile"],
            _ => [],
        };
}
