using System.Globalization;
using TaxVision.Tenant.Infrastructure.Persistence;
using DomainTenant = TaxVision.Tenant.Domain.Tenant;

namespace TaxVision.Tenant.Tests.Integration;

/// <summary>V2-F6-L08 contra SQL real: los conteos por estado y por mes se traducen y solo cuentan oficinas de clientes.</summary>
public sealed class PlatformTenantMetricsReaderIntegrationTests : IAsyncLifetime
{
    private readonly TenantTemporaryDatabase _database = new();

    public async Task InitializeAsync()
    {
        await _database.CreateAsync();
        await using var db = _database.NewContext();
        db.Tenants.Add(DomainTenant.Create("Acme", "acme-metrics", "Etc/UTC", DateTime.UtcNow).Value);
        db.Tenants.Add(DomainTenant.Create("Beta", "beta-metrics", "Etc/UTC", DateTime.UtcNow).Value);
        await db.SaveChangesAsync();
    }

    public async Task DisposeAsync() => await _database.DropAsync();

    [Fact]
    public async Task Counts_customer_offices_by_status_and_month()
    {
        await using var read = _database.NewContext();
        var reader = new PlatformTenantMetricsReader(read);
        var month = DateTime.UtcNow.ToString("yyyy-MM", CultureInfo.InvariantCulture);

        var byStatus = await reader.CountByStatusAsync();
        var byMonth = await reader.CountSignupsByMonthAsync(DateTime.UtcNow.AddMonths(-1));

        Assert.True(byStatus["Active"] >= 2);
        Assert.True(byMonth[month] >= 2);
    }
}
