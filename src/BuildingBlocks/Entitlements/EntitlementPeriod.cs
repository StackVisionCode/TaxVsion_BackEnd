namespace BuildingBlocks.Entitlements;

/// <summary>Cuándo se mide o se reinicia una clave.</summary>
public enum EntitlementPeriod
{
    /// <summary>Sin período: feature o capacidad.</summary>
    None,

    /// <summary>Se evalúa en cada operación; no acumula.</summary>
    PerOperation,

    /// <summary>Concurrencia: cuenta lo que está en curso.</summary>
    Instant,

    /// <summary>Se reinicia el día del mes en que empezó el período de la suscripción.</summary>
    SubscriptionMonth,
}
