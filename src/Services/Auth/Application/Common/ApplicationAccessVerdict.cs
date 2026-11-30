namespace TaxVision.Auth.Application.Common;

/// <summary>
/// Respuesta de la política. <see cref="IdentityOnly"/>: el portal sin derecho, pero con la app disponible; solo abre
/// el token restringido (alta de MFA o cambio obligatorio, APP-016).
/// </summary>
public enum ApplicationAccessVerdict
{
    Allowed,
    Grace,
    NotIncluded,
    IdentityOnly,
}
