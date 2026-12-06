using BuildingBlocks.Tenancy;
using TaxVision.Auth.Domain.RefreshTokens;
using TaxVision.Auth.Domain.Users;

namespace TaxVision.Auth.Application.Common;

/// <summary>
/// Quién abre sesión en cada app: el cliente en <see cref="SessionSurface.Mobile"/> y el staff de la oficina en
/// <see cref="SessionSurface.CrmMobile"/>. Esas cadenas se renuevan sin binding de host. Lista explícita: una app
/// nueva se agrega aquí a propósito. La consola (<see cref="SessionSurface.PlatformConsole"/>) es solo del operador
/// de la oficina de plataforma. La app de soporte (<see cref="SessionSurface.SupportMobile"/>) se retiró (V2-F9-L03):
/// nadie abre ni renueva sesión ahí y la respuesta es la de credenciales inválidas.
/// </summary>
public static class MobileSurfacePolicy
{
    public static bool Allows(User user, SessionSurface surface) =>
        surface switch
        {
            SessionSurface.Mobile => user.ActorType == UserActorType.CustomerPortal,
            SessionSurface.SupportMobile => false,
            SessionSurface.CrmMobile => user.ActorType is UserActorType.TenantEmployee or UserActorType.TenantAdmin,
            SessionSurface.PlatformConsole => user.ActorType == UserActorType.PlatformAdmin
                && user.TenantId == PlatformTenant.Id,
            _ => true,
        };

    /// <summary>Superficie retirada: sus cadenas vivas tampoco se renuevan.</summary>
    public static bool IsRetired(SessionSurface surface) => surface == SessionSurface.SupportMobile;
}
