namespace BuildingBlocks.Entitlements;

/// <summary>Estado explícito del valor de una clave.</summary>
public enum EntitlementValueState
{
    /// <summary>La clave no está en la foto: rige el valor de plataforma.</summary>
    NotConfigured,

    /// <summary>Feature apagada.</summary>
    Disabled,

    /// <summary>Feature encendida.</summary>
    Enabled,

    /// <summary>Hasta n; 0 es cero.</summary>
    Limited,

    /// <summary>Sin tope comercial; rigen el máximo técnico y el antiabuso.</summary>
    Unlimited,
}
