namespace TaxVision.Scribe.Domain.Templates;

/// <summary>
/// El ajuste manual del carril (PlatformAdmin) solo puede restringir una política (03 §4.4): llevar una
/// <c>OfficePreferred</c> al sistema sí; sacar por un buzón una <c>SystemOnly</c> o <c>SystemBranded</c>, nunca.
/// </summary>
public static class DispatchScopeOverrideRule
{
    public const string SystemScope = "System";
    public const string OfficeScope = "TenantPreferred";

    /// <summary>Si el ajuste se puede guardar para una clave con esa política.</summary>
    public static bool IsAllowed(SenderPolicy declared, string? requestedScope) =>
        requestedScope != OfficeScope || declared == SenderPolicy.OfficePreferred;

    /// <summary>La política que vale con el ajuste puesto. Uno que relajaría se ignora.</summary>
    public static SenderPolicy Effective(SenderPolicy declared, string? overrideScope) =>
        overrideScope == SystemScope && declared == SenderPolicy.OfficePreferred
            ? SenderPolicy.SystemBranded
            : declared;
}
