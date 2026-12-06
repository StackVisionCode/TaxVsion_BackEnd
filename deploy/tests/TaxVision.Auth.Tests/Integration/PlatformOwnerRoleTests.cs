using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using TaxVision.Auth.Domain.Roles;
using TaxVision.Auth.Infrastructure.Persistence;

namespace TaxVision.Auth.Tests.Integration;

/// <summary>V2-F1-L03: la migración deja un único rol Platform Owner, de sistema, solo en la oficina de plataforma.</summary>
public sealed class PlatformOwnerRoleTests
{
    [Fact]
    public async Task Owner_role_exists_once_in_the_platform_tenant_only()
    {
        await using var db = new AuthDbContext(
            new DbContextOptionsBuilder<AuthDbContext>().UseSqlServer(AuthIntegrationDatabase.ConnectionString).Options,
            new NoTenant()
        );

        var owner = Assert.Single(
            await db.Roles.IgnoreQueryFilters().Where(role => role.Name == Role.SystemPlatformOwner).ToListAsync()
        );

        Assert.Equal(PlatformTenant.Id, owner.TenantId);
        Assert.True(owner.IsSystem);
        Assert.True(owner.IsActive);
        Assert.Null(owner.TargetActorType);
    }

    private sealed class NoTenant : ITenantContext
    {
        public Guid TenantId => Guid.Empty;
        public bool HasTenant => false;

        public void SetTenant(Guid id) { }
    }
}
