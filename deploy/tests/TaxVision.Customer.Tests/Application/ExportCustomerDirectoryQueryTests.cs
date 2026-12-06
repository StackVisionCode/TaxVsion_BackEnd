using System.Text;
using System.Text.RegularExpressions;
using BuildingBlocks.Results;
using BuildingBlocks.Web.Csv;
using Microsoft.EntityFrameworkCore;
using TaxVision.Customer.Application.Abstractions;
using TaxVision.Customer.Application.Customers;
using TaxVision.Customer.Application.Customers.Queries;
using TaxVision.Customer.Domain.Audit;
using TaxVision.Customer.Domain.Customers;
using TaxVision.Customer.Domain.Customers.ValueObjects;
using TaxVision.Customer.Domain.FiscalProfiles;
using TaxVision.Customer.Infrastructure.Persistence;
using TaxVision.Customer.Infrastructure.Persistence.Repositories;
using DomainCustomer = TaxVision.Customer.Domain.Customers.Customer;

namespace TaxVision.Customer.Tests.Application;

/// <summary>
/// CSV del directorio para el TenantAdmin (DV2-23b): una fila por cliente de su oficina, responsables por nombre, el
/// identificador fiscal solo enmascarado, tope de filas y la descarga auditada sin contenido.
/// </summary>
public sealed partial class ExportCustomerDirectoryQueryTests
{
    private const string FullTaxIdentifier = "123456789";
    private static readonly Guid Office = Guid.NewGuid();
    private static readonly Guid Admin = Guid.NewGuid();
    private static readonly Guid Preparer = Guid.NewGuid();

    [Fact]
    public async Task Tax_identifier_is_masked()
    {
        await using var db = NewContext();
        await SeedAsync(db, Office, "Ada Client", FullTaxIdentifier);

        var export = await ExportAsync(db, Office);

        var row = Assert.Single(export.Rows);
        Assert.Equal("•••-••-6789", row[^1]);
        Assert.Equal("Grace Preparer", row[6]);
        Assert.Equal("(555) 123-4567", row[4]);
    }

    [Fact]
    public async Task Never_contains_nine_consecutive_digits()
    {
        await using var db = NewContext();
        await SeedAsync(db, Office, "Ada Client", FullTaxIdentifier);
        await SeedAsync(db, Office, "Bob Client", "987654321");

        var export = await ExportAsync(db, Office);

        var csv = Encoding.UTF8.GetString(CsvWriter.WriteWithBom(export.Headers, export.Rows));
        Assert.DoesNotMatch(NineDigits(), csv);
        Assert.DoesNotContain(FullTaxIdentifier, csv);
        Assert.Equal(2, export.Rows.Count);
    }

    [Fact]
    public async Task Only_the_token_tenant()
    {
        await using var db = NewContext();
        await SeedAsync(db, Office, "Ada Client", FullTaxIdentifier);
        await SeedAsync(db, Guid.NewGuid(), "Other Office Client", "987654321");

        var export = await ExportAsync(db, Office);

        Assert.Equal("Ada Client", Assert.Single(export.Rows)[0]);
    }

    [Fact]
    public async Task Caps_rows()
    {
        await using var db = NewContext();

        var result = await ExportCustomerDirectoryHandler.Handle(
            Query(Office),
            new OversizedReader(),
            new FixedStaffNames(),
            new CustomerAuditWriter(db),
            db,
            CancellationToken.None
        );

        Assert.True(result.IsFailure);
        Assert.Equal("Export.TooLarge", result.Error.Code);
        var log = Assert.Single(db.CustomerAuditLogs.IgnoreQueryFilters());
        Assert.Equal("denied.too_large", log.Outcome);
    }

    [Fact]
    public async Task Export_is_audited_without_content()
    {
        await using var db = NewContext();
        await SeedAsync(db, Office, "Ada Client", FullTaxIdentifier);

        await ExportAsync(db, Office);

        var log = Assert.Single(db.CustomerAuditLogs.IgnoreQueryFilters());
        Assert.Equal(CustomerAuditAction.DirectoryExported, log.Action);
        Assert.Equal("granted", log.Outcome);
        Assert.Equal(Office, log.TenantId);
        Assert.Equal(Admin, log.ActorUserId);
        Assert.Equal(Guid.Empty, log.CustomerId);
        Assert.Contains("\"rows\":1", log.Details);
        Assert.DoesNotContain("Ada", log.Details);
    }

    [Fact]
    public async Task Pages_through_the_directory()
    {
        await using var db = NewContext();
        var reader = new PagedReader(ExportCustomerDirectoryHandler.PageSize * 2 + 5);

        var result = await ExportCustomerDirectoryHandler.Handle(
            Query(Office),
            reader,
            new FixedStaffNames(),
            new CustomerAuditWriter(db),
            db,
            CancellationToken.None
        );

        Assert.Equal(ExportCustomerDirectoryHandler.PageSize * 2 + 5, result.Value.Rows.Count);
        Assert.Equal(3, reader.PagesRead);
    }

    private static async Task<CustomerDirectoryExport> ExportAsync(CustomerDbContext db, Guid tenantId)
    {
        var result = await ExportCustomerDirectoryHandler.Handle(
            Query(tenantId),
            new CustomerDirectoryExportReader(db),
            new FixedStaffNames(),
            new CustomerAuditWriter(db),
            db,
            CancellationToken.None
        );
        Assert.True(result.IsSuccess);
        return result.Value;
    }

    private static ExportCustomerDirectoryQuery Query(Guid tenantId) =>
        new(tenantId, Admin, CustomerStatusFilter.All, "203.0.113.7", "Mozilla/5.0", "corr-export");

    private static CustomerDbContext NewContext() => CustomerAdminSummaryTests.CreateContext(Guid.NewGuid().ToString());

    private static async Task SeedAsync(CustomerDbContext db, Guid tenantId, string name, string taxIdentifier)
    {
        var parts = name.Split(' ');
        var customer = DomainCustomer
            .Register(
                tenantId,
                CustomerKind.Individual,
                PersonalName.Create(parts[0], parts[1]).Value,
                null,
                // Sin Guid en el correo: un Guid puede traer 9 dígitos seguidos.
                EmailAddress.Create($"{parts[0].ToLowerInvariant()}@example.test").Value,
                PhoneNumber.Create("+15551234567").Value,
                Language.En,
                Admin
            )
            .Value;
        Assert.True(customer.AssignPreparer(Preparer, Admin).IsSuccess);
        Assert.True(
            customer
                .SetFiscalProfile(
                    FiscalSubjectKind.Individual,
                    Encoding.UTF8.GetBytes(taxIdentifier),
                    taxIdentifier,
                    taxIdentifier[^4..],
                    null,
                    null,
                    false,
                    null,
                    null,
                    Admin
                )
                .IsSuccess
        );
        db.Customers.Add(customer);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
    }

    [GeneratedRegex(@"\d{9}")]
    private static partial Regex NineDigits();

    private sealed class FixedStaffNames : IStaffNameDirectory
    {
        public Task<IReadOnlyDictionary<Guid, string>> GetNamesAsync(Guid tenantId, CancellationToken ct) =>
            Task.FromResult<IReadOnlyDictionary<Guid, string>>(
                new Dictionary<Guid, string> { [Preparer] = "Grace Preparer" }
            );
    }

    private sealed class OversizedReader : ICustomerDirectoryExportReader
    {
        public Task<int> CountAsync(Guid tenantId, CustomerStatusFilter status, CancellationToken ct) =>
            Task.FromResult(ExportCustomerDirectoryHandler.MaxRows + 1);

        public Task<IReadOnlyList<CustomerDirectoryExportRow>> ReadPageAsync(
            Guid tenantId,
            CustomerStatusFilter status,
            int pageIndex,
            int size,
            CancellationToken ct
        ) => throw new InvalidOperationException("No debe leer filas por encima del tope.");
    }

    private sealed class PagedReader(int total) : ICustomerDirectoryExportReader
    {
        public int PagesRead { get; private set; }

        public Task<int> CountAsync(Guid tenantId, CustomerStatusFilter status, CancellationToken ct) =>
            Task.FromResult(total);

        public Task<IReadOnlyList<CustomerDirectoryExportRow>> ReadPageAsync(
            Guid tenantId,
            CustomerStatusFilter status,
            int pageIndex,
            int size,
            CancellationToken ct
        )
        {
            PagesRead++;
            var count = Math.Clamp(total - pageIndex * size, 0, size);
            IReadOnlyList<CustomerDirectoryExportRow> rows = Enumerable
                .Range(0, count)
                .Select(i => new CustomerDirectoryExportRow(
                    $"Client {pageIndex}-{i}",
                    CustomerKind.Individual,
                    CustomerStatus.Active,
                    null,
                    null,
                    DateTime.UtcNow,
                    null,
                    null,
                    []
                ))
                .ToList();
            return Task.FromResult(rows);
        }
    }
}
