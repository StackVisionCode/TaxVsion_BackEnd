using BuildingBlocks.Authorization;
using TaxVision.Auth.Domain.Roles;

namespace TaxVision.Auth.Tests.Permissions;

// SCR-002: los mappings evento → plantilla los gestiona solo la plataforma; ninguna oficina los recibe.
public sealed class ScribeEventMappingsWritePermissionTests
{
    [Fact]
    public void The_mapping_write_permission_is_platform_only()
    {
        var definition = Assert.Single(
            PermissionCatalog.All,
            permission => permission.Code == ScribePermissions.EventMappingsWrite
        );

        Assert.Equal(new Guid("a1000000-0000-0000-0000-000000000084"), definition.Id);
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
        Assert.DoesNotContain(ScribePermissions.EventMappingsWrite, PermissionCatalog.SystemRoleDefaults(role));
    }

    [Fact]
    public void The_read_permission_stays_with_the_office()
    {
        Assert.Contains(
            ScribePermissions.EventMappingsRead,
            PermissionCatalog.SystemRoleDefaults(Role.SystemTenantAdmin)
        );
    }
}
