using BuildingBlocks.Entitlements;
using TaxVision.Subscription.Domain.AddOns;
using TaxVision.Subscription.Domain.Catalog;

namespace TaxVision.Subscription.Application.Catalog.Labels;

/// <summary>
/// COM-017: textos en/es que sirve la API para planes, módulos y add-ons, con la misma forma que los de las claves
/// (<see cref="EntitlementLabels"/>). Sin textos propios se usa el nombre y la descripción en los dos idiomas.
/// </summary>
public static class CatalogLabels
{
    public static EntitlementLabels Of(LocalizedLabel? labels, string name, string description) =>
        labels is null
            ? new EntitlementLabels(new EntitlementLabel(name, description), new EntitlementLabel(name, description))
            : new EntitlementLabels(
                new EntitlementLabel(labels.EnName, labels.EnDescription),
                new EntitlementLabel(labels.EsName, labels.EsDescription)
            );

    public static EntitlementLabels Of(Module module) => Of(module.Labels, module.Name, module.Description);

    /// <summary>El add-on de un módulo lleva los textos del módulo.</summary>
    public static EntitlementLabels Of(AddOnDefinition definition, IReadOnlyCollection<Module> modules)
    {
        if (
            definition.Labels is null
            && string.Equals(definition.Category, "module", StringComparison.OrdinalIgnoreCase)
        )
        {
            var module = modules.FirstOrDefault(candidate =>
                string.Equals(candidate.AddOnCode, definition.Code.Value, StringComparison.OrdinalIgnoreCase)
            );
            if (module is not null)
                return Of(module);
        }

        return Of(definition.Labels, definition.Name, definition.Description);
    }
}
