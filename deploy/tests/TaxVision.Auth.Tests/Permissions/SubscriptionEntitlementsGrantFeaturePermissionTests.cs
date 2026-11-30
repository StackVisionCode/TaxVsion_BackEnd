using BuildingBlocks.Authorization;
using TaxVision.Auth.Domain.Roles;

namespace TaxVision.Auth.Tests.Permissions;

// Conceder una feature o un módulo por excepción es de plataforma y va aparte de subscription.admin.cross_tenant.
public sealed class SubscriptionEntitlementsGrantFeaturePermissionTests
{
    [Fact]
    public void The_grant_feature_permission_is_platform_only_with_its_own_id()
    {
        var definition = Assert.Single(
            PermissionCatalog.All,
            permission => permission.Code == SubscriptionPermissions.EntitlementsGrantFeature
        );

        Assert.Equal(new Guid("a1000000-0000-0000-0000-00000000023c"), definition.Id);
        Assert.Equal("subscription", definition.Module);
        Assert.True(definition.PlatformOnly);
        Assert.False(definition.IsAssignableByTenant);
        Assert.False(definition.IsCustomerPortal);
    }

    [Theory]
    [InlineData(Role.SystemTenantAdmin)]
    [InlineData(Role.SystemEmployee)]
    [InlineData(Role.SystemCustomerPortal)]
    public void No_office_or_portal_role_gets_it_by_default(string role)
    {
        Assert.DoesNotContain(
            SubscriptionPermissions.EntitlementsGrantFeature,
            PermissionCatalog.SystemRoleDefaults(role)
        );
    }
}
