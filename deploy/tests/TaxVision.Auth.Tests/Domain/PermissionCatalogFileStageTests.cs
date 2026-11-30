using TaxVision.Auth.Domain.Roles;
using Xunit;

namespace TaxVision.Auth.Tests.Domain;

/// <summary>La zona temporal de CloudStorage es solo M2M: el permiso existe para el token de servicio y nadie más.</summary>
public sealed class PermissionCatalogFileStageTests
{
    [Fact]
    public void The_stage_permission_is_platform_only_and_never_assignable()
    {
        var permission = Assert.Single(PermissionCatalog.All, p => p.Code == "cloudstorage.file.stage");

        Assert.Equal(new Guid("a1000000-0000-0000-0000-00000000023d"), permission.Id);
        Assert.True(permission.PlatformOnly);
        Assert.False(permission.IsAssignableByTenant);
        Assert.False(permission.IsCustomerPortal);
        Assert.Single(PermissionCatalog.All, p => p.Id == permission.Id);
    }
}
