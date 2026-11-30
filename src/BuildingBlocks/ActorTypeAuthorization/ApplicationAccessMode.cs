namespace BuildingBlocks.ActorTypeAuthorization;

/// <summary>Modo del control de aplicación de un servicio (lo decide su política de plataforma).</summary>
public enum ApplicationAccessMode
{
    /// <summary>No se comprueba nada.</summary>
    Off,

    /// <summary>Registra lo que habría denegado y deja pasar.</summary>
    Measure,

    /// <summary>Deniega.</summary>
    Enforce,
}
