namespace TaxVision.Auth.Domain.ApplicationAccess;

/// <summary>Interruptor del acceso por aplicación (lo cambia PlatformAdmin en <see cref="PlatformApplicationAccessPolicy"/>).</summary>
public enum ApplicationAccessMode
{
    /// <summary>No mira el derecho: todo entra como antes.</summary>
    Off,

    /// <summary>Deja entrar y registra lo que habría denegado.</summary>
    Measure,

    /// <summary>Deniega y corta las sesiones de la aplicación perdida.</summary>
    Enforce,
}
