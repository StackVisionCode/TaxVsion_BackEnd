namespace TaxVision.Auth.Domain.Platform;

/// <summary>Modo del «pasa todo» de PlatformAdmin (DV2-11): hoy, medir o aplicar.</summary>
public enum PlatformAuthorizationMode
{
    /// <summary>Comportamiento actual: PlatformAdmin pasa sin comprobar el permiso.</summary>
    Legacy,

    /// <summary>Pasa igual, pero registra lo que se habría negado.</summary>
    Observe,

    /// <summary>Exige el permiso de plataforma.</summary>
    Enforce,
}
