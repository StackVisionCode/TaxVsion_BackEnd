using TaxVision.Subscription.Application.Abstractions;
using TaxVision.Subscription.Application.Common;
using TaxVision.Subscription.Domain.AddOns;

namespace TaxVision.Subscription.Application.AddOns;

/// <summary>
/// Valores de la oficina para decidir la elegibilidad de un add-on: edición + excepciones vigentes + lo que conceden sus
/// add-ons activos. Lo comparten la landing, el CRM y la compra para que nunca se contradigan.
/// </summary>
public static class TenantEligibilityValues
{
    public static async Task<IReadOnlyDictionary<string, string>> OfAsync(
        IReadOnlyDictionary<string, string> editionValues,
        Guid tenantId,
        IReadOnlyList<TenantAddOn> owned,
        ITenantEntitlementOverrideRepository overrides,
        IAddOnDefinitionRepository addOnDefinitions,
        DateTime nowUtc,
        CancellationToken ct
    )
    {
        var values = EditionValues.WithOverrides(
            editionValues,
            await overrides.GetByTenantIdAsync(tenantId, ct),
            nowUtc
        );
        // Todos los estados: un add-on retirado del catálogo sigue concediendo mientras esté activo.
        return owned.Any(addOn => addOn.Status == AddOnStatus.Active)
            ? EditionValues.WithActiveAddOns(values, owned, await addOnDefinitions.GetAllAsync(ct))
            : values;
    }
}
