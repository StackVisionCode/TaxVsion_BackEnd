using System.Text;
using Microsoft.EntityFrameworkCore;
using TaxVision.Customer.Application.Abstractions;
using TaxVision.Customer.Application.Customers;
using TaxVision.Customer.Application.Customers.Queries;
using TaxVision.Customer.Application.Platform;
using TaxVision.Customer.Domain.Audit;
using TaxVision.Customer.Domain.Customers;
using TaxVision.Customer.Domain.Customers.ValueObjects;
using TaxVision.Customer.Domain.FiscalProfiles;
using TaxVision.Customer.Domain.Relations;
using TaxVision.Customer.Infrastructure.Exports;
using TaxVision.Customer.Infrastructure.Persistence;
using TaxVision.Customer.Infrastructure.Persistence.Repositories;
using DomainCustomer = TaxVision.Customer.Domain.Customers.Customer;

namespace TaxVision.Customer.Tests.Integration;

/// <summary>
/// CSV del directorio en SQL Server: la lectura por páginas se traduce, el identificador sale enmascarado, la descarga
/// queda en la auditoría de la oficina y la consola la ve como metadato (V2-F5-L06).
/// </summary>
public sealed class CustomerDirectoryExportTests(CustomerTemporaryDatabase database)
    : IClassFixture<CustomerTemporaryDatabase>
{
    private static readonly Guid Admin = Guid.NewGuid();
    private static readonly Guid Preparer = Guid.NewGuid();
    private readonly Guid _office = Guid.NewGuid();

    [Fact]
    public async Task Export_is_audited()
    {
        await SeedAsync(_office, "Ada", "123456789");
        await SeedAsync(Guid.NewGuid(), "Other", "987654321");

        await using (var db = database.NewContext(Guid.Empty))
        {
            var result = await ExportCustomerDirectoryHandler.Handle(
                new ExportCustomerDirectoryQuery(
                    _office,
                    Admin,
                    CustomerStatusFilter.All,
                    "203.0.113.7",
                    "Mozilla/5.0",
                    "corr-export"
                ),
                new CustomerDirectoryExportReader(db),
                new NoStaffNames(),
                new CustomerAuditWriter(db),
                db,
                CancellationToken.None
            );

            var row = Assert.Single(result.Value.Rows);
            Assert.Equal("•••-••-6789", row[^1]);
        }

        await using var check = database.NewContext(Guid.Empty);
        var log = Assert.Single(
            await check
                .CustomerAuditLogs.IgnoreQueryFilters()
                .Where(l => l.TenantId == _office && l.Action == CustomerAuditAction.DirectoryExported)
                .ToListAsync()
        );
        Assert.Equal("granted", log.Outcome);
        Assert.Equal(Admin, log.ActorUserId);

        var audit = await new CustomerPlatformReadService(check).ListRevealAuditAsync(_office, 1, 50, default);
        var entry = Assert.Single(audit.Items);
        Assert.Equal(CustomerAuditAction.DirectoryExported, entry.Action);
        Assert.Null(entry.CustomerId);
    }

    [Fact]
    public async Task Full_tax_identifiers_are_read_only_for_the_office()
    {
        await SeedAsync(_office, "Ada", "123456789");
        await SeedAsync(Guid.NewGuid(), "Other", "987654321");

        await using var db = database.NewContext(Guid.Empty);
        var rows = await new CustomerDirectoryExportReader(db).ReadPageAsync(
            _office,
            CustomerStatusFilter.All,
            0,
            10,
            CancellationToken.None
        );
        var ciphers = await new TaxIdentifierCipherReader(db).ReadAsync(
            _office,
            [.. rows.Select(r => r.CustomerId)],
            CancellationToken.None
        );

        var cipher = Assert.Single(ciphers);
        Assert.Equal(Assert.Single(rows).CustomerId, cipher.Key);
        Assert.Equal("123456789", Encoding.UTF8.GetString(cipher.Value));
    }

    [Fact]
    public async Task Related_tax_identifiers_are_read_only_for_the_office()
    {
        var ada = await SeedAsync(_office, "Ada", "123456789");
        await SeedSpouseAsync(_office, ada, "Sam", "111223333");
        var otherOffice = Guid.NewGuid();
        var other = await SeedAsync(otherOffice, "Other", "987654321");
        await SeedSpouseAsync(otherOffice, other, "Foreign", "444556666");

        await using var db = database.NewContext(Guid.Empty);
        var related = await new TaxIdentifierCipherReader(db).ReadRelatedAsync(
            _office,
            [ada, other],
            CancellationToken.None
        );

        var spouse = Assert.Single(Assert.Single(related));
        Assert.Equal(
            (ada, "Sam Client", RelationshipKind.Spouse, true),
            (spouse.CustomerId, spouse.Name, spouse.Relationship, spouse.IsActive)
        );
        Assert.Equal("111223333", Encoding.UTF8.GetString(spouse.Cipher));
    }

    [Fact]
    public async Task Summary_counts_in_sql()
    {
        await SeedAsync(_office, "Ada", "123456789");
        await SeedAsync(_office, "Bob", "987654321");

        await using var db = database.NewContext(Guid.Empty);
        var summary = await new CustomerPlatformReadService(db).GetTenantSummaryAsync(_office, default);

        Assert.Equal(new CustomerTenantSummaryResponse(2, 2, 0, 0, 2, 0), summary);
    }

    private async Task<Guid> SeedAsync(Guid tenantId, string firstName, string taxIdentifier)
    {
        var customer = DomainCustomer
            .Register(
                tenantId,
                CustomerKind.Individual,
                PersonalName.Create(firstName, "Client").Value,
                null,
                EmailAddress.Create($"export-{Guid.NewGuid():N}@example.test").Value,
                null,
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
                    $"bi-{Guid.NewGuid():N}",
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
        await using var db = database.NewContext(tenantId);
        db.Customers.Add(customer);
        await db.SaveChangesAsync();
        return customer.Id;
    }

    private async Task SeedSpouseAsync(Guid tenantId, Guid customerId, string firstName, string taxIdentifier)
    {
        await using var db = database.NewContext(tenantId);
        var customer = await db.Customers.Include(c => c.Relations).SingleAsync(c => c.Id == customerId);
        var relation = customer
            .AddRelation(
                RelationshipKind.Spouse,
                RelationPurpose.TaxHouseholdMember,
                PersonalName.Create(firstName, "Client").Value,
                null,
                null,
                null,
                null,
                Admin
            )
            .Value;
        await db.SaveChangesAsync();
        Assert.True(
            customer
                .SetRelationFiscalProfile(
                    relation.Id,
                    TaxRelationshipRole.Spouse,
                    Encoding.UTF8.GetBytes(taxIdentifier),
                    $"bi-{Guid.NewGuid():N}",
                    taxIdentifier[^4..],
                    2025,
                    false,
                    true,
                    Admin
                )
                .IsSuccess
        );
        await db.SaveChangesAsync();
    }

    private sealed class NoStaffNames : IStaffNameDirectory
    {
        public Task<IReadOnlyDictionary<Guid, string>> GetNamesAsync(Guid tenantId, CancellationToken ct) =>
            Task.FromResult<IReadOnlyDictionary<Guid, string>>(new Dictionary<Guid, string>());
    }
}
