using TaxVision.Auth.Application.Common;
using TaxVision.Auth.Domain.RefreshTokens;
using TaxVision.Auth.Domain.Sessions;
using TaxVision.Auth.Domain.Tenants;
using TaxVision.Auth.Domain.Users;

namespace TaxVision.Auth.Tests.Application;

/// <summary>La tabla de verdad del claim <c>app</c> (03 §4.3): superficie + actor → aplicación.</summary>
public sealed class ClientApplicationResolverTests
{
    [Theory]
    [InlineData(SessionSurface.Workspace, UserActorType.TenantEmployee, "crm_web")]
    [InlineData(SessionSurface.Workspace, UserActorType.TenantAdmin, "crm_web")]
    [InlineData(SessionSurface.Workspace, UserActorType.CustomerPortal, "client_portal")]
    [InlineData(SessionSurface.Mobile, UserActorType.CustomerPortal, "client_mobile")]
    [InlineData(SessionSurface.Mobile, UserActorType.PlatformAdmin, "platform_support")]
    [InlineData(SessionSurface.Workspace, UserActorType.PlatformAdmin, "platform_console")]
    [InlineData(SessionSurface.Account, UserActorType.TenantAdmin, "office_account")]
    [InlineData(SessionSurface.Mobile, UserActorType.TenantEmployee, "crm_mobile")]
    [InlineData(SessionSurface.Mobile, UserActorType.TenantAdmin, "crm_mobile")]
    public void Each_surface_and_actor_has_one_application(SessionSurface surface, UserActorType actor, string code)
    {
        Assert.Equal(code, ClientApplicationCodes.Code(ClientApplicationResolver.Resolve(surface, actor)));
    }

    [Theory]
    [InlineData(ClientApplication.ClientPortal, "access.client_portal")]
    [InlineData(ClientApplication.ClientMobile, "access.client_mobile")]
    [InlineData(ClientApplication.CrmMobile, "access.crm_mobile")]
    [InlineData(ClientApplication.CrmWeb, null)]
    public void Only_the_three_sold_applications_have_an_entitlement_key(ClientApplication application, string? key)
    {
        Assert.Equal(key, ClientApplicationCodes.EntitlementKey(application));
    }

    [Fact]
    public void Each_sold_application_cuts_one_channel_and_its_actors()
    {
        var portal = ClientApplicationResolver.SessionScopeOf(ClientApplication.ClientPortal);
        var mobile = ClientApplicationResolver.SessionScopeOf(ClientApplication.ClientMobile);
        var crm = ClientApplicationResolver.SessionScopeOf(ClientApplication.CrmMobile);

        Assert.Equal(SessionChannel.Web, portal.Channel);
        Assert.Equal([UserActorType.CustomerPortal], portal.Actors);
        Assert.Equal(SessionChannel.Mobile, mobile.Channel);
        Assert.Equal([UserActorType.CustomerPortal], mobile.Actors);
        Assert.Equal(SessionChannel.Mobile, crm.Channel);
        Assert.Equal([UserActorType.TenantEmployee, UserActorType.TenantAdmin], crm.Actors);
    }
}
