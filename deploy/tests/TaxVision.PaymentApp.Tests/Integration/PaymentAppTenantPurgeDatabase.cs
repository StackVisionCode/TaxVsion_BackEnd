using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using TaxVision.PaymentApp.Infrastructure.Persistence;

namespace TaxVision.PaymentApp.Tests.Integration;

/// <summary>V2-F5-L11: contexto sobre la base temporal de PaymentApp, sin tenant (la purga usa el del evento).</summary>
internal static class PaymentAppTenantPurgeDatabase
{
    public static PaymentAppDbContext NewContext() =>
        new(
            new DbContextOptionsBuilder<PaymentAppDbContext>().UseSqlServer(PaymentAppWolverineHost.Connection).Options,
            new NoTenant()
        );

    private sealed class NoTenant : ITenantContext
    {
        public Guid TenantId => Guid.Empty;
        public bool HasTenant => false;

        public void SetTenant(Guid id) { }
    }
}
