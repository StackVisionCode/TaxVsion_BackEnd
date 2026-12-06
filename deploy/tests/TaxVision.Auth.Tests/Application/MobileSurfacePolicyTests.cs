using BuildingBlocks.Tenancy;
using TaxVision.Auth.Application.Common;
using TaxVision.Auth.Domain.RefreshTokens;
using TaxVision.Auth.Domain.Users;

namespace TaxVision.Auth.Tests.Application;

/// <summary>Cada app abre sesión solo a su actor (cliente, CRM); la de soporte se retiró y no admite a nadie.</summary>
public sealed class MobileSurfacePolicyTests
{
    [Theory]
    [InlineData(SessionSurface.Mobile, UserActorType.CustomerPortal, true)]
    [InlineData(SessionSurface.Mobile, UserActorType.PlatformAdmin, false)]
    [InlineData(SessionSurface.Mobile, UserActorType.TenantEmployee, false)]
    [InlineData(SessionSurface.SupportMobile, UserActorType.PlatformAdmin, false)]
    [InlineData(SessionSurface.SupportMobile, UserActorType.CustomerPortal, false)]
    [InlineData(SessionSurface.SupportMobile, UserActorType.TenantAdmin, false)]
    [InlineData(SessionSurface.CrmMobile, UserActorType.TenantEmployee, true)]
    [InlineData(SessionSurface.CrmMobile, UserActorType.TenantAdmin, true)]
    [InlineData(SessionSurface.CrmMobile, UserActorType.CustomerPortal, false)]
    [InlineData(SessionSurface.CrmMobile, UserActorType.PlatformAdmin, false)]
    [InlineData(SessionSurface.Workspace, UserActorType.TenantEmployee, true)]
    [InlineData(SessionSurface.Account, UserActorType.TenantAdmin, true)]
    public void Each_app_admits_only_its_actor(SessionSurface surface, UserActorType actor, bool allowed)
    {
        Assert.Equal(allowed, MobileSurfacePolicy.Allows(NewUser(actor), surface));
    }

    [Theory]
    [InlineData(SessionSurface.Mobile, true)]
    [InlineData(SessionSurface.SupportMobile, true)]
    [InlineData(SessionSurface.CrmMobile, true)]
    [InlineData(SessionSurface.Workspace, false)]
    [InlineData(SessionSurface.Account, false)]
    public void The_three_apps_are_app_surfaces(SessionSurface surface, bool isApp)
    {
        Assert.Equal(isApp, surface.IsApp());
    }

    private static User NewUser(UserActorType actor) =>
        User.Register(
            actor == UserActorType.PlatformAdmin ? PlatformTenant.Id : Guid.NewGuid(),
            "Ana",
            "Test",
            $"{Guid.NewGuid():N}@example.test",
            "hash",
            actor,
            actor == UserActorType.CustomerPortal ? Guid.NewGuid() : null
        ).Value;
}
