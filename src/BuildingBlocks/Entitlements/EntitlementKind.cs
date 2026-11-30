namespace BuildingBlocks.Entitlements;

/// <summary>Cómo se interpreta una clave y dónde se hace cumplir.</summary>
public enum EntitlementKind
{
    /// <summary>Se tiene o no se tiene (booleano o módulo).</summary>
    Feature,

    /// <summary>Tope por operación (duración de una reunión, firmantes por solicitud).</summary>
    Limit,

    /// <summary>Consumo que se reinicia cada período.</summary>
    Quota,

    /// <summary>Cantidad que se mantiene mientras dure la suscripción (asientos, bytes).</summary>
    Capacity,

    /// <summary>Cuántos a la vez (llamadas simultáneas).</summary>
    Concurrency,
}
