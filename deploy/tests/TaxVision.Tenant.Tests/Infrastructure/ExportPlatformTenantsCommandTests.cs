using TaxVision.Tenant.Application.Platform;
using TaxVision.Tenant.Application.Tenants.Platform;
using TaxVision.Tenant.Infrastructure.Persistence;
using TaxVision.Tenant.Tests.TestSupport;

namespace TaxVision.Tenant.Tests.Infrastructure;

/// <summary>V2-F5-L03: la exportación del directorio se audita y solo lleva datos de la oficina.</summary>
public sealed class ExportPlatformTenantsCommandTests
{
    [Fact]
    public async Task Export_is_audited_with_row_count()
    {
        await using var db = ListPlatformTenantsQueryTests.NewDb();
        ListPlatformTenantsQueryTests.Seed(db, "Acme Tax", "acme-tax", "pro", "Active", null);
        ListPlatformTenantsQueryTests.Seed(db, "Beta Tax", "beta-tax", "basic", "Active", null);
        await db.SaveChangesAsync();
        var bus = new RecordingMessageBus();
        var unitOfWork = new PublishOrderUnitOfWork(bus);

        var result = await ExportPlatformTenantsHandler.Handle(
            new ExportPlatformTenantsCommand(new PlatformTenantFilter(PlanCode: "pro"), OperatorStamps.Operator),
            new PlatformTenantReader(db),
            unitOfWork,
            bus,
            TimeProvider.System,
            CancellationToken.None
        );

        Assert.True(result.IsSuccess);
        var row = Assert.Single(result.Value.Rows);
        Assert.Equal("Acme Tax", row[1]);
        Assert.DoesNotContain(result.Value.Headers, h => h.Contains("Email", StringComparison.OrdinalIgnoreCase));
        Assert.EndsWith(".csv", result.Value.FileName);
        var audit = OperatorStamps.SingleAudit(bus.Published);
        Assert.Equal(TenantOperatorAudit.DirectoryExported, audit.Action);
        Assert.True(audit.IsSensitiveRead);
        Assert.Contains("\"rows\":1", audit.AfterJson);
        Assert.Equal([0], unitOfWork.PublishedAtSave);
    }

    [Fact]
    public async Task Office_names_cannot_inject_spreadsheet_formulas()
    {
        await using var db = ListPlatformTenantsQueryTests.NewDb();
        ListPlatformTenantsQueryTests.Seed(db, "=HYPERLINK(\"x\")", "formula-office", "pro", "Active", null);
        await db.SaveChangesAsync();

        var result = await ExportPlatformTenantsHandler.Handle(
            new ExportPlatformTenantsCommand(new PlatformTenantFilter()),
            new PlatformTenantReader(db),
            new CountingUnitOfWork(),
            new RecordingMessageBus(),
            TimeProvider.System,
            CancellationToken.None
        );

        Assert.StartsWith("'=", Assert.Single(result.Value.Rows)[1]);
    }

    [Fact]
    public async Task Without_stamp_nothing_is_recorded()
    {
        await using var db = ListPlatformTenantsQueryTests.NewDb();
        var bus = new RecordingMessageBus();

        var result = await ExportPlatformTenantsHandler.Handle(
            new ExportPlatformTenantsCommand(new PlatformTenantFilter()),
            new PlatformTenantReader(db),
            new CountingUnitOfWork(),
            bus,
            TimeProvider.System,
            CancellationToken.None
        );

        Assert.True(result.IsSuccess);
        Assert.Empty(bus.Published);
    }
}
