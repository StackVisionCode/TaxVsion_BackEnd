using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Application.Platform.Queries;
using TaxVision.Auth.Infrastructure.Persistence;
using TaxVision.Auth.Infrastructure.Persistence.Repositories;

namespace TaxVision.Auth.Tests.Integration;

/// <summary>
/// V2-F2-L03 contra SQL Server: los filtros se traducen a SQL y la consulta fija la oficina de plataforma.
/// Solo lee: la tabla es de solo agregar y una fila de prueba quedaría 6 años.
/// </summary>
public sealed class PlatformAuditReaderTests
{
    [Fact]
    public async Task Filters_translate_to_sql_and_stay_on_the_platform_office()
    {
        await using var db = NewContext();
        var reader = new PlatformAuditReader(db);
        var to = DateTime.UtcNow;
        var from = to.AddDays(-31);

        var all = await reader.ListAsync(new PlatformAuditFilter(null, null, null, from, to), 1, 100, default);
        var none = await reader.ListAsync(
            new PlatformAuditFilter(Guid.NewGuid(), Guid.NewGuid(), "platform.nothing", from, to),
            1,
            10,
            default
        );
        var export = await reader.ExportAsync(new PlatformAuditFilter(null, null, null, from, to), 5, default);

        Assert.All(all.Items, entry => Assert.Equal(PlatformTenant.Id, entry.TenantId));
        Assert.True(all.Items.Count <= 100);
        Assert.Equal(0, none.TotalCount);
        Assert.Empty(none.Items);
        Assert.True(export.Count <= 5);
        Assert.Equal(
            export.OrderByDescending(entry => entry.OccurredAtUtc).Select(e => e.Id),
            export.Select(e => e.Id)
        );
    }

    [Fact]
    public async Task The_office_access_filter_translates_to_sql()
    {
        await using var db = NewContext();

        var page = await new PlatformAuditReader(db).ListAsync(
            new PlatformAuditFilter(
                null,
                Guid.NewGuid(),
                null,
                null,
                null,
                ExcludedActions: ListTaxOffixAccessHandler.HiddenActions
            ),
            1,
            10,
            default
        );

        Assert.Equal(0, page.TotalCount);
    }

    private static AuthDbContext NewContext() =>
        new(
            new DbContextOptionsBuilder<AuthDbContext>().UseSqlServer(AuthIntegrationDatabase.ConnectionString).Options,
            new OfficeTenantContext()
        );

    // Contexto de otra oficina: la consulta debe fijar el tenant de plataforma por sí misma.
    private sealed class OfficeTenantContext : ITenantContext
    {
        public Guid TenantId { get; } = Guid.NewGuid();
        public bool HasTenant => true;

        public void SetTenant(Guid id) { }
    }
}
