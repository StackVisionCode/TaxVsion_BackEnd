namespace TaxVision.Mobile.Domain.Access;

/// <summary>Interruptor del acceso a la app del cliente en Mobile (lo cambia PlatformAdmin en <see cref="MobileAppAccessPolicy"/>).</summary>
public enum MobileAppAccessMode
{
    /// <summary>No se comprueba ni el derecho ni la aplicación del token.</summary>
    Off,

    /// <summary>Registra lo que habría denegado y deja pasar.</summary>
    Measure,

    /// <summary>Deniega con <c>Mobile.ApplicationAccessNotIncluded</c> o <c>Authz.ApplicationNotAllowed</c>.</summary>
    Enforce,
}
