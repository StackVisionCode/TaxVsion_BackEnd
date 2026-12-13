using TaxVision.Subscription.Domain.AddOns;

namespace TaxVision.Subscription.Application.AddOns;

/// <summary>
/// Cuándo tiene sentido comprar un add-on. Lo comparten el read model del Account (que pinta el estado) y
/// la compra (que la rechaza), para que la pantalla y el backend nunca digan cosas distintas.
/// </summary>
public static class AddOnEligibilityRules
{
    /// <summary>Prefijo de las features que habilitan un módulo, igual que en el catálogo de planes.</summary>
    private const string ModuleFeaturePrefix = "module.";

    /// <summary>Módulos que aporta el add-on.</summary>
    public static IReadOnlyList<string> ModulesOf(AddOnDefinition definition) =>
        definition
            .Features.Where(feature =>
                feature.Enabled && feature.FeatureKey.Value.StartsWith(ModuleFeaturePrefix, StringComparison.Ordinal)
            )
            .Select(feature => feature.FeatureKey.Value[ModuleFeaturePrefix.Length..])
            .ToList();

    /// <summary>
    /// Incluido cuando el plan ya habilita TODOS los módulos que el add-on aporta: comprarlo no daría nada
    /// nuevo. Un add-on sin módulos (p. ej. solo cupos) nunca se da por incluido.
    /// </summary>
    public static bool IsIncludedInPlan(AddOnDefinition definition, IReadOnlyList<string> enabledModules)
    {
        var modules = ModulesOf(definition);
        return modules.Count > 0
            && modules.All(module => enabledModules.Contains(module, StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>
    /// F8: incluido por clave. La edición ya da todo lo que concede (feature en True, cuota ilimitada), o el plan ya
    /// trae sus módulos: comprarlo no daría nada nuevo.
    /// </summary>
    public static bool IsIncludedInEdition(
        AddOnDefinition definition,
        IReadOnlyList<string> enabledModules,
        IReadOnlyDictionary<string, string> editionValues
    ) => IsIncludedInPlan(definition, enabledModules) || definition.IsCoveredBy(editionValues);

    /// <summary>
    /// Una clave que la edición debe tener en True para que el add-on sirva (p. ej. el módulo de correo para un buzón
    /// extra); null si no falta nada. Los requisitos son datos de la definición (Inv. 08).
    /// </summary>
    public static string? MissingPrerequisite(
        AddOnDefinition definition,
        IReadOnlyDictionary<string, string> editionValues
    ) => definition.Prerequisites.MissingIn(editionValues);

    /// <summary>
    /// ¿Ya lo tiene? Cuenta lo vigente y lo pausado; un add-on que admite varias instancias se puede repetir.
    /// </summary>
    public static bool AlreadyOwned(AddOnDefinition definition, IReadOnlyList<TenantAddOn> owned) =>
        !definition.StacksByUnit
        && owned.Any(addOn =>
            addOn.BlocksAnotherPurchase
            && string.Equals(addOn.AddOnCode, definition.Code.Value, StringComparison.OrdinalIgnoreCase)
        );

    /// <summary>
    /// PW-25 (D-89): hasta cuándo sirve el mismo add-on ya cancelado pero pagado; null si no lo hay. Comprarlo antes
    /// de esa fecha sería cobrar dos veces el mismo período. Los que se suman por unidades sí se pueden comprar.
    /// </summary>
    public static DateTime? CancelledButActiveUntil(
        AddOnDefinition definition,
        IReadOnlyList<TenantAddOn> owned,
        DateTime nowUtc
    ) =>
        definition.StacksByUnit
            ? null
            : owned
                .Where(addOn =>
                    addOn.Status == AddOnStatus.Cancelled
                    && addOn.GrantsAccess(nowUtc)
                    && string.Equals(addOn.AddOnCode, definition.Code.Value, StringComparison.OrdinalIgnoreCase)
                )
                .Max(addOn => (DateTime?)addOn.CurrentPeriodEndUtc);

    /// <summary>
    /// Hay otro add-on activo del mismo <c>MutexGroup</c> (p. ej. otro tramo de storage) que impide esta compra.
    /// Lo evalúa igual que el guard de compra (<c>AddOnPurchaseEligibility</c>) para que read-model y write-side
    /// nunca digan cosas distintas: la pantalla no debe pintar comprable algo que el POST va a rechazar.
    /// El lookup de MutexGroup por código se calcula una vez por request con <c>MutexGroupLookupFor</c>.
    /// </summary>
    public static bool BlockedByMutex(
        AddOnDefinition definition,
        IReadOnlyList<TenantAddOn> owned,
        IReadOnlyDictionary<string, string?> mutexGroupByCode
    )
    {
        if (definition.MutexGroup is null)
            return false;
        foreach (var ownedAddOn in owned)
        {
            if (!ownedAddOn.BlocksAnotherPurchase)
                continue;
            if (string.Equals(ownedAddOn.AddOnCode, definition.Code.Value, StringComparison.OrdinalIgnoreCase))
                continue;
            if (!mutexGroupByCode.TryGetValue(ownedAddOn.AddOnCode, out var ownedGroup) || ownedGroup is null)
                continue;
            if (string.Equals(ownedGroup, definition.MutexGroup, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    /// <summary>Diccionario <c>Code → MutexGroup</c> del catálogo para resolver los <c>owned</c> sin re-consultar.</summary>
    public static IReadOnlyDictionary<string, string?> MutexGroupLookupFor(IEnumerable<AddOnDefinition> definitions) =>
        definitions.ToDictionary(d => d.Code.Value, d => d.MutexGroup, StringComparer.OrdinalIgnoreCase);
}
