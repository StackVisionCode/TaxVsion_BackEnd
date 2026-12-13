using System.Reflection;
using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Web.Security;
using TaxVision.Auth.Api.Controllers;

namespace TaxVision.Auth.Tests.Api;

/// <summary>
/// F3-03 (SP-12): cambiar el correo propio pide reautenticación reciente al personal y al operador. El portal queda
/// fuera hasta que tenga la pantalla "Confirm it's you".
/// </summary>
public sealed class CredentialsControllerEmailChangeTests
{
    [Fact]
    public void Staff_must_reauthenticate_before_changing_their_own_email()
    {
        var method = typeof(CredentialsController).GetMethod(nameof(CredentialsController.RequestEmailChange))!;

        var attribute = method.GetCustomAttribute<RequireRecentAuthenticationAttribute>();

        Assert.NotNull(attribute);
        Assert.Equal([ActorType.TenantEmployee, ActorType.TenantAdmin, ActorType.PlatformAdmin], attribute.ActorTypes);
    }
}
