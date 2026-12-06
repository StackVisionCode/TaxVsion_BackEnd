using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using TaxVision.Scribe.Infrastructure.Persistence;

namespace TaxVision.Scribe.Tests.Integration;

/// <summary>V2-F5-L11: contexto sobre la base temporal de Scribe, sin tenant (la purga usa el del evento).</summary>
internal static class ScribeTenantPurgeDatabase
{
    public static ScribeDbContext NewContext() =>
        new(
            new DbContextOptionsBuilder<ScribeDbContext>()
                .UseSqlServer(ScribeIntegrationDatabase.ConnectionString)
                .Options,
            new NoTenant()
        );

    private sealed class NoTenant : ITenantContext
    {
        public Guid TenantId => Guid.Empty;
        public bool HasTenant => false;

        public void SetTenant(Guid id) { }
    }
}
