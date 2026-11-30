using BuildingBlocks.Results;

namespace BuildingBlocks.Entitlements;

/// <summary>Errores comunes del cumplimiento de entitlements.</summary>
public static class EntitlementErrors
{
    /// <summary>La oficina no tiene una clave <c>Feature</c> (403; el CRM avisa una vez por clave).</summary>
    public static Error FeatureUnavailable(string key) =>
        new Error("Entitlement.FeatureUnavailable", "This feature is not part of your office's plan.").WithParams(
            ("key", key)
        );
}
