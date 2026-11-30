namespace BuildingBlocks.Entitlements;

/// <summary>Qué hace el consumidor sin proyección o sin libro de la clave.</summary>
public enum EntitlementFailureMode
{
    /// <summary>Deniega o usa el valor de plataforma como techo: nunca ilimitado por falta de dato.</summary>
    Closed,

    /// <summary>Deja pasar (decisión consciente: bloquear por consistencia eventual daña más).</summary>
    Open,
}
