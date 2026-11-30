namespace BuildingBlocks.Entitlements;

/// <summary>Resultado de comparar un valor con el rango técnico de su clave.</summary>
public enum EntitlementRangeVerdict
{
    Within,
    ExceedsTechnicalMaximum,
    BelowTechnicalMinimum,
    UnlimitedNotAllowed,
}
