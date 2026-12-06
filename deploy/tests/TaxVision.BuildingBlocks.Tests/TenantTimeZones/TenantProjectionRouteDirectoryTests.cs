using BuildingBlocks.Tenancy;
using BuildingBlocks.TenantTimeZones;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace TaxVision.BuildingBlocks.Tests.TenantTimeZones;

/// <summary>La proyección local de oficinas responde si una oficina existe, sin llamar a Tenant.</summary>
public sealed class TenantProjectionRouteDirectoryTests
{
    [Fact]
    public async Task Projected_office_exists_and_other_does_not()
    {
        var known = Guid.NewGuid();
        var services = new ServiceCollection();
        var databaseName = Guid.NewGuid().ToString();
        services.AddDbContext<TestDbContext>(o => o.UseInMemoryDatabase(databaseName));
        services.AddTenantProjectionRouteDirectory<TestDbContext>();
        await using var provider = services.BuildServiceProvider();

        await using (var scope = provider.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TestDbContext>();
            db.Add(TenantTimeZoneProjection.Create(known, "America/New_York", null, DateTime.UtcNow));
            await db.SaveChangesAsync();
        }

        await using var check = provider.CreateAsyncScope();
        var directory = check.ServiceProvider.GetRequiredService<ITenantRouteDirectory>();
        Assert.True(await directory.ExistsAsync(known));
        Assert.False(await directory.ExistsAsync(Guid.NewGuid()));
    }

    private sealed class TestDbContext(DbContextOptions<TestDbContext> options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder) =>
            modelBuilder.ApplyTenantTimeZoneProjection();
    }
}
