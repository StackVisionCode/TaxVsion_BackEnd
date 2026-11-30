using TaxVision.Auth.Domain.RefreshTokens;
using TaxVision.Auth.Domain.Sessions;
using TaxVision.Auth.Domain.Tenants;
using TaxVision.Auth.Domain.Users;

namespace TaxVision.Auth.Application.Common;

/// <summary>
/// Tabla única de verdad de la aplicación (03 §4.3): la usan el claim <c>app</c>, la política de acceso y la retirada
/// de sesiones. Superficie + actor, nunca lo que diga el cliente.
/// </summary>
public static class ClientApplicationResolver
{
    public static ClientApplication Resolve(SessionSurface surface, UserActorType actor) =>
        (surface, actor) switch
        {
            (SessionSurface.Account, _) => ClientApplication.OfficeAccount,
            (SessionSurface.Mobile, UserActorType.CustomerPortal) => ClientApplication.ClientMobile,
            (SessionSurface.Mobile, UserActorType.PlatformAdmin) => ClientApplication.PlatformSupport,
            (SessionSurface.Mobile, _) => ClientApplication.CrmMobile,
            (_, UserActorType.CustomerPortal) => ClientApplication.ClientPortal,
            (_, UserActorType.PlatformAdmin) => ClientApplication.PlatformConsole,
            _ => ClientApplication.CrmWeb,
        };

    /// <summary>Canal y actores cuyas sesiones se cortan al perder una aplicación vendida (03 §10.1).</summary>
    public static ApplicationSessionScope SessionScopeOf(ClientApplication application) =>
        application switch
        {
            ClientApplication.ClientPortal => new(SessionChannel.Web, [UserActorType.CustomerPortal]),
            ClientApplication.ClientMobile => new(SessionChannel.Mobile, [UserActorType.CustomerPortal]),
            ClientApplication.CrmMobile => new(
                SessionChannel.Mobile,
                [UserActorType.TenantEmployee, UserActorType.TenantAdmin]
            ),
            _ => throw new ArgumentOutOfRangeException(nameof(application), application, "Not a sold application."),
        };
}
