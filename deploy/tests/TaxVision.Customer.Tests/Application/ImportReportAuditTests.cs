using Microsoft.EntityFrameworkCore;
using TaxVision.Customer.Application.Imports;
using TaxVision.Customer.Domain.Audit;
using TaxVision.Customer.Infrastructure.Persistence.Repositories;

namespace TaxVision.Customer.Tests.Application;

/// <summary>F3-02 (SP-18): bajar el reporte de una importación (lleva nombres) deja rastro de quién y cuándo.</summary>
public sealed class ImportReportAuditTests
{
    [Fact]
    public async Task Downloading_the_import_report_is_audited_without_its_content()
    {
        await using var db = CustomerAdminSummaryTests.CreateContext(Guid.NewGuid().ToString());
        var tenantId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var importId = Guid.NewGuid();
        var now = new DateTime(2026, 12, 10, 8, 0, 0, DateTimeKind.Utc);

        await ImportReportAudit.RecordDownloadAsync(
            new CustomerAuditWriter(db),
            db,
            tenantId,
            userId,
            importId,
            "csv",
            "203.0.113.7",
            "agent",
            "trace-1",
            now,
            CancellationToken.None
        );

        var log = Assert.Single(db.CustomerAuditLogs.IgnoreQueryFilters());
        Assert.Equal(CustomerAuditAction.ImportReportDownloaded, log.Action);
        Assert.Equal("granted", log.Outcome);
        Assert.Equal(tenantId, log.TenantId);
        Assert.Equal(userId, log.ActorUserId);
        Assert.Equal(Guid.Empty, log.CustomerId);
        Assert.Equal($"{{\"importId\":\"{importId}\",\"format\":\"csv\"}}", log.Details);
    }
}
