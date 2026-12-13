using Microsoft.EntityFrameworkCore;
using TaxVision.Customer.Application.Customers;
using TaxVision.Customer.Domain.Audit;
using TaxVision.Customer.Infrastructure.Persistence.Repositories;

namespace TaxVision.Customer.Tests.Application;

/// <summary>F3-02 (SP-35): abrir la ficha de un cliente deja rastro de quién y cuándo, sin sus datos.</summary>
public sealed class CustomerRecordViewAuditTests
{
    [Fact]
    public async Task Opening_a_customer_record_is_audited_without_its_content()
    {
        await using var db = CustomerAdminSummaryTests.CreateContext(Guid.NewGuid().ToString());
        var tenantId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var customerId = Guid.NewGuid();
        var now = new DateTime(2026, 12, 11, 8, 0, 0, DateTimeKind.Utc);

        await CustomerRecordViewAudit.RecordAsync(
            new CustomerAuditWriter(db),
            db,
            tenantId,
            userId,
            customerId,
            "203.0.113.7",
            "agent",
            "trace-1",
            now,
            CancellationToken.None
        );

        var log = Assert.Single(db.CustomerAuditLogs.IgnoreQueryFilters());
        Assert.Equal(CustomerAuditAction.RecordViewed, log.Action);
        Assert.Equal("granted", log.Outcome);
        Assert.Equal(tenantId, log.TenantId);
        Assert.Equal(userId, log.ActorUserId);
        Assert.Equal(customerId, log.CustomerId);
        Assert.Equal(now, log.OccurredAtUtc);
        Assert.Null(log.Details);
    }
}
