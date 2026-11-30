namespace BuildingBlocks.Entitlements;

/// <summary>Cómo un add-on se combina con el valor de la clave.</summary>
public enum EntitlementAddOnRule
{
    Or,
    Sum,
    Max,
    Replace,

    /// <summary>Ningún add-on vende esta clave.</summary>
    NotSold,
}
