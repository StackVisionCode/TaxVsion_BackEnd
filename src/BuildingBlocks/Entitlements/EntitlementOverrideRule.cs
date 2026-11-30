namespace BuildingBlocks.Entitlements;

/// <summary>Si una excepción por oficina puede fijar la clave.</summary>
public enum EntitlementOverrideRule
{
    /// <summary>La excepción reemplaza el valor de la edición.</summary>
    Replace,
    NotOverridable,
}
