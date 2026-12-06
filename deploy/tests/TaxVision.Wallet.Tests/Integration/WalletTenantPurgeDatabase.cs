using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using TaxVision.Wallet.Infrastructure.Persistence;

namespace TaxVision.Wallet.Tests.Integration;

/// <summary>V2-F5-L11: contexto sobre la base temporal de Wallet, sin tenant (la purga usa el del evento).</summary>
internal static class WalletTenantPurgeDatabase
{
    public static WalletDbContext NewContext() =>
        new(
            new DbContextOptionsBuilder<WalletDbContext>()
                .UseSqlServer(WalletIntegrationDatabase.ConnectionString)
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
