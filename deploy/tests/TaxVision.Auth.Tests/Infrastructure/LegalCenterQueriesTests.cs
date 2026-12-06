using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using TaxVision.Auth.Domain.Tenants;
using TaxVision.Auth.Domain.Terms;
using TaxVision.Auth.Infrastructure.Persistence;
using TaxVision.Auth.Infrastructure.Persistence.Repositories;

namespace TaxVision.Auth.Tests.Infrastructure;

/// <summary>Legal Center: la aceptación se cuenta sobre las mismas oficinas que el total (cliente y activas).</summary>
public sealed class LegalCenterQueriesTests
{
    private sealed class NoTenantContext : ITenantContext
    {
        public Guid TenantId => Guid.Empty;
        public bool HasTenant => false;

        public void SetTenant(Guid tenantId) { }
    }

    private static AuthDbContext CreateContext(string databaseName) =>
        new(
            new DbContextOptionsBuilder<AuthDbContext>().UseInMemoryDatabase(databaseName).Options,
            new NoTenantContext()
        );

    private static Tenant Office(TenantKind kind, bool active)
    {
        var id = Guid.NewGuid();
        var tenant = Tenant.Register(id, "Office", $"o{id:N}"[..20], kind, "America/New_York").Value;
        if (!active)
            tenant.Deactivate();
        return tenant;
    }

    [Fact]
    public async Task Acceptance_counts_only_active_customer_offices()
    {
        var databaseName = Guid.NewGuid().ToString();
        var versionId = Guid.NewGuid();
        var active = Office(TenantKind.Customer, active: true);
        var inactive = Office(TenantKind.Customer, active: false);
        var gone = Guid.NewGuid();

        await using (var seed = CreateContext(databaseName))
        {
            seed.Tenants.AddRange(active, inactive);
            foreach (var tenantId in new[] { active.Id, active.Id, inactive.Id, gone })
                seed.TenantTermsAcceptances.Add(
                    TenantTermsAcceptance.Accept(
                        tenantId,
                        Guid.NewGuid(),
                        "2026-12",
                        versionId,
                        null,
                        "ReAcceptance",
                        null,
                        null,
                        DateTime.UtcNow
                    )
                );
            await seed.SaveChangesAsync();
        }

        await using var db = CreateContext(databaseName);
        var queries = new LegalCenterQueries(db);

        var counts = await queries.AcceptedOfficeCountsAsync([versionId]);

        Assert.Equal(1, counts[versionId]);
        Assert.Equal(1, await queries.ActiveCustomerOfficeCountAsync());
    }
}
