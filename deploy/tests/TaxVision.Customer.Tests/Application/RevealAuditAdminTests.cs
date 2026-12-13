using System.Text.Json;
using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using TaxVision.Customer.Application.Platform;
using TaxVision.Customer.Domain.Audit;
using TaxVision.Customer.Infrastructure.Persistence;

namespace TaxVision.Customer.Tests.Application;

/// <summary>
/// Auditoría de revelados para la consola: quién, cuándo, resultado y sobre qué cliente. Nunca el valor, ni la IP ni el
/// navegador del empleado; y la consulta queda registrada como lectura sensible del operador.
/// </summary>
public sealed class RevealAuditAdminTests
{
    private const string LeakedIdentifier = "123456789";
    private static readonly Guid Office = Guid.NewGuid();
    private static readonly Guid Employee = Guid.NewGuid();
    private static readonly DateTime At = new(2026, 12, 1, 15, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task Never_returns_identifier_values()
    {
        PersonalDataFreeContract.AssertHasNoPersonalFields(typeof(CustomerRevealAuditEntryResponse));
        var customerId = Guid.NewGuid();
        await using var db = await SeedAsync(customerId);

        var page = await new CustomerPlatformReadService(db).ListRevealAuditAsync(Office, 1, 50, default);

        var json = JsonSerializer.Serialize(page);
        Assert.DoesNotContain(LeakedIdentifier, json);
        Assert.DoesNotContain("203.0.113.7", json);
        Assert.DoesNotContain("Mozilla", json);
        var entry = Assert.Single(page.Items, e => e.Action == CustomerAuditAction.FiscalProfileTaxIdentifierRevealed);
        Assert.Equal(new CustomerRevealAuditEntryResponse(customerId, Employee, entry.Action, "granted", At), entry);
    }

    [Fact]
    public async Task Lists_reveals_and_exports_of_that_office_only()
    {
        await using var db = await SeedAsync(Guid.NewGuid());

        var page = await new CustomerPlatformReadService(db).ListRevealAuditAsync(Office, 1, 50, default);

        Assert.Equal(4, page.TotalCount);
        Assert.Equal(
            [
                CustomerAuditAction.FullTaxIdsExportDownloaded,
                CustomerAuditAction.FullTaxIdsExported,
                CustomerAuditAction.DirectoryExported,
                CustomerAuditAction.FiscalProfileTaxIdentifierRevealed,
            ],
            page.Items.Select(e => e.Action)
        );
        // La exportación no es sobre un cliente puntual.
        Assert.Null(page.Items[0].CustomerId);
    }

    [Fact]
    public async Task Reading_is_recorded_as_a_sensitive_read()
    {
        await using var db = await SeedAsync(Guid.NewGuid());
        var bus = new FakeMessageBus();
        var stamp = new PlatformOperatorStamp(Guid.NewGuid(), "198.51.100.20", "corr-1");

        var result = await ListCustomerRevealAuditHandler.Handle(
            new ListCustomerRevealAuditQuery(Office, 1, 50, stamp),
            new CustomerPlatformReadService(db),
            bus,
            CancellationToken.None
        );

        Assert.True(result.IsSuccess);
        var record = Assert.IsType<PlatformOperatorActionRecordedIntegrationEvent>(Assert.Single(bus.Published));
        Assert.True(record.IsSensitiveRead);
        Assert.Equal(Office, record.TargetTenantId);
        Assert.Equal(stamp.OperatorUserId, record.OperatorUserId);
        Assert.Equal(CustomerOperatorAudit.RevealAuditRead, record.Action);
        Assert.DoesNotContain(LeakedIdentifier, JsonSerializer.Serialize(record));
    }

    private static async Task<CustomerDbContext> SeedAsync(Guid customerId)
    {
        var db = CustomerAdminSummaryTests.CreateContext(Guid.NewGuid().ToString());
        db.CustomerAuditLogs.AddRange(
            Log(Office, customerId, CustomerAuditAction.FiscalProfileTaxIdentifierRevealed, At, LeakedIdentifier),
            Log(Office, Guid.Empty, CustomerAuditAction.DirectoryExported, At.AddHours(1), "{\"rows\":3}"),
            Log(Office, Guid.Empty, CustomerAuditAction.FullTaxIdsExported, At.AddHours(2), "{\"rows\":3}"),
            Log(Office, Guid.Empty, CustomerAuditAction.FullTaxIdsExportDownloaded, At.AddHours(3), null),
            // Otra acción y otra oficina: fuera.
            Log(Office, customerId, CustomerAuditAction.ProfileUpdatedFromForm, At, null),
            Log(Guid.NewGuid(), customerId, CustomerAuditAction.FiscalProfileTaxIdentifierRevealed, At, null)
        );
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        return db;
    }

    private static CustomerAuditLog Log(Guid tenantId, Guid customerId, string action, DateTime at, string? details) =>
        CustomerAuditLog.Create(
            tenantId,
            customerId,
            Employee,
            action,
            "granted",
            "203.0.113.7",
            "Mozilla/5.0",
            "corr-office",
            details,
            at
        );
}
