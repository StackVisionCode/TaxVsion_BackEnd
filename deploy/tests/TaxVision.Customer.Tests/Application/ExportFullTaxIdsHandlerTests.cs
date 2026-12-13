using System.Text;
using BuildingBlocks.Results;
using ICSharpCode.SharpZipLib.Zip;
using Microsoft.EntityFrameworkCore;
using TaxVision.Customer.Application.Abstractions;
using TaxVision.Customer.Application.Customers;
using TaxVision.Customer.Application.Customers.Exports;
using TaxVision.Customer.Application.Customers.Queries;
using TaxVision.Customer.Domain.Audit;
using TaxVision.Customer.Domain.Customers;
using TaxVision.Customer.Domain.Customers.ValueObjects;
using TaxVision.Customer.Domain.FiscalProfiles;
using TaxVision.Customer.Domain.Relations;
using TaxVision.Customer.Infrastructure.Exports;
using TaxVision.Customer.Infrastructure.Persistence;
using TaxVision.Customer.Infrastructure.Persistence.Repositories;
using DomainCustomer = TaxVision.Customer.Domain.Customers.Customer;

namespace TaxVision.Customer.Tests.Application;

/// <summary>
/// Exportación con el identificador fiscal completo (D-45): ZIP cifrado con contraseña, enlace de 24 horas que sirve
/// varias veces, y emisión y descargas registradas sin valores.
/// </summary>
public sealed class ExportFullTaxIdsHandlerTests
{
    private static readonly Guid Office = Guid.NewGuid();
    private static readonly Guid Admin = Guid.NewGuid();

    private readonly MemoryStore _store = new();

    [Fact]
    public async Task The_archive_opens_only_with_the_password_and_carries_the_full_identifier()
    {
        await using var db = NewContext();
        await SeedAsync(db, Office, "Ada", FiscalSubjectKind.Individual, "123456789");
        await SeedAsync(db, Office, "Bob", FiscalSubjectKind.Business, "987654321");
        await SeedAsync(db, Guid.NewGuid(), "Other", FiscalSubjectKind.Individual, "555443333");

        var result = await ExportAsync(db);

        Assert.True(result.IsSuccess);
        Assert.Equal(2, result.Value.Rows);
        var content = Assert.Single(_store.Files).Value.File.Content;
        Assert.DoesNotContain("123-45-6789", Encoding.UTF8.GetString(content));
        Assert.ThrowsAny<Exception>(() => ReadCsv(content, "not-the-password"));
        var csv = ReadCsv(content, result.Value.Password);
        Assert.Contains("123-45-6789", csv);
        Assert.Contains("98-7654321", csv);
        Assert.DoesNotContain("555-44-3333", csv);
        Assert.DoesNotContain("Other", csv);
    }

    [Fact]
    public async Task Spouses_and_dependents_come_after_their_client_with_the_relationship()
    {
        await using var db = NewContext();
        await SeedAsync(db, Office, "Ada", FiscalSubjectKind.Individual, "123456789");
        await SeedAsync(db, Office, "Bob", FiscalSubjectKind.Individual, "987654321");
        await SeedRelationAsync(
            db,
            "Ada",
            "Sam",
            RelationshipKind.Spouse,
            RelationPurpose.TaxHouseholdMember,
            "111223333"
        );
        await SeedRelationAsync(db, "Ada", "Kid", RelationshipKind.Child, RelationPurpose.Dependent, "broken");
        await SeedAsync(db, Guid.NewGuid(), "Other", FiscalSubjectKind.Individual, "555443333");
        await SeedRelationAsync(
            db,
            "Other",
            "Foreign",
            RelationshipKind.Spouse,
            RelationPurpose.Dependent,
            "444556666"
        );

        var result = await ExportAsync(db);

        Assert.Equal(4, result.Value.Rows);
        var csv = ReadCsv(Assert.Single(_store.Files).Value.File.Content, result.Value.Password);
        var lines = csv.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => line.TrimEnd('\r')).ToList();
        Assert.EndsWith("Tax ID,Relationship,Related client", lines[0]);
        Assert.StartsWith("Ada Client,", lines[1]);
        Assert.EndsWith("123-45-6789,,", lines[1]);
        Assert.StartsWith("Kid Client,", lines[2]);
        Assert.EndsWith("Unavailable,Child (dependent),Ada Client", lines[2]);
        Assert.StartsWith("Sam Client,", lines[3]);
        Assert.EndsWith("111-22-3333,Spouse,Ada Client", lines[3]);
        Assert.StartsWith("Bob Client,", lines[4]);
        Assert.DoesNotContain("444-55-6666", csv);
        Assert.DoesNotContain("Foreign", csv);
        Assert.Equal("{\"rows\":4}", Assert.Single(db.CustomerAuditLogs.IgnoreQueryFilters()).Details);
    }

    [Fact]
    public async Task A_relation_name_never_runs_as_a_formula()
    {
        await using var db = NewContext();
        await SeedAsync(db, Office, "Ada", FiscalSubjectKind.Individual, "123456789");
        await SeedRelationAsync(db, "Ada", "=1+1", RelationshipKind.Spouse, RelationPurpose.Dependent, "111223333");

        var result = await ExportAsync(db);

        Assert.Contains("'=1+1 Client", ReadCsv(Assert.Single(_store.Files).Value.File.Content, result.Value.Password));
    }

    [Fact]
    public async Task The_entry_is_encrypted_with_aes_256()
    {
        await using var db = NewContext();
        await SeedAsync(db, Office, "Ada", FiscalSubjectKind.Individual, "123456789");

        await ExportAsync(db);

        using var zip = new ZipFile(new MemoryStream(Assert.Single(_store.Files).Value.File.Content));
        var entry = zip[0];
        Assert.True(entry.IsCrypted);
        Assert.Equal(256, entry.AESKeySize);
    }

    [Fact]
    public async Task The_link_is_stored_hashed_for_24_hours_and_the_password_is_never_stored()
    {
        await using var db = NewContext();

        var result = await ExportAsync(db);

        var token = result.Value.Url[FullTaxIdExportLinks.DownloadPathPrefix.Length..];
        var (hash, saved) = Assert.Single(_store.Files);
        Assert.Equal(FullTaxIdExportLinks.Hash(token), hash);
        Assert.Equal(TimeSpan.FromHours(24), saved.Lifetime);
        Assert.Equal((Office, Admin), (saved.File.TenantId, saved.File.RequestedByUserId));
        Assert.InRange(result.Value.ExpiresAtUtc, DateTime.UtcNow.AddHours(23.9), DateTime.UtcNow.AddHours(24));
        Assert.Equal(20, result.Value.Password.Length);
        Assert.DoesNotContain(result.Value.Password, Encoding.UTF8.GetString(saved.File.Content));
    }

    [Fact]
    public async Task An_unreadable_cipher_does_not_stop_the_others()
    {
        await using var db = NewContext();
        await SeedAsync(db, Office, "Ada", FiscalSubjectKind.Individual, "123456789", "broken");
        await SeedAsync(db, Office, "Bob", FiscalSubjectKind.Individual, "987654321");

        var result = await ExportAsync(db);

        var csv = ReadCsv(Assert.Single(_store.Files).Value.File.Content, result.Value.Password);
        Assert.Contains("Unavailable", csv);
        Assert.Contains("987-65-4321", csv);
    }

    [Fact]
    public async Task The_issue_is_audited_without_values()
    {
        await using var db = NewContext();
        await SeedAsync(db, Office, "Ada", FiscalSubjectKind.Individual, "123456789");

        var result = await ExportAsync(db);

        var log = Assert.Single(db.CustomerAuditLogs.IgnoreQueryFilters());
        Assert.Equal(CustomerAuditAction.FullTaxIdsExported, log.Action);
        Assert.Equal(("granted", Office, Admin), (log.Outcome, log.TenantId, log.ActorUserId));
        Assert.Equal("{\"rows\":1}", log.Details);
        Assert.DoesNotContain(result.Value.Password, log.Details);
    }

    [Fact]
    public async Task Above_the_cap_nothing_is_created()
    {
        await using var db = NewContext();

        var result = await ExportAsync(db, new OversizedReader());

        Assert.Equal("Export.TooLarge", result.Error.Code);
        Assert.Empty(_store.Files);
        Assert.Equal("denied.too_large", Assert.Single(db.CustomerAuditLogs.IgnoreQueryFilters()).Outcome);
    }

    [Fact]
    public async Task Every_download_is_recorded()
    {
        await using var db = NewContext();
        var export = await ExportAsync(db);
        var token = export.Value.Url[FullTaxIdExportLinks.DownloadPathPrefix.Length..];

        var first = await DownloadAsync(db, token);
        var second = await DownloadAsync(db, token);

        Assert.True(first.IsSuccess);
        Assert.Equal(first.Value.Content, second.Value.Content);
        var downloads = db
            .CustomerAuditLogs.IgnoreQueryFilters()
            .Where(log => log.Action == CustomerAuditAction.FullTaxIdsExportDownloaded)
            .ToList();
        Assert.Equal(2, downloads.Count);
        Assert.All(downloads, log => Assert.Equal((Office, Admin), (log.TenantId, log.ActorUserId)));
        Assert.All(downloads, log => Assert.Equal("203.0.113.7", log.IpAddress));
    }

    [Theory]
    [InlineData("short")]
    [InlineData("AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
    [InlineData("AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA/A")]
    public async Task An_unknown_or_expired_link_is_not_found_and_records_nothing(string token)
    {
        await using var db = NewContext();

        var result = await DownloadAsync(db, token);

        Assert.Equal("Export.NotFound", result.Error.Code);
        Assert.Empty(db.CustomerAuditLogs.IgnoreQueryFilters());
    }

    private Task<Result<FullTaxIdExportResponse>> ExportAsync(
        CustomerDbContext db,
        ICustomerDirectoryExportReader? reader = null
    ) =>
        ExportFullTaxIdsHandler.Handle(
            new ExportFullTaxIdsCommand(Office, Admin, "203.0.113.7", "Mozilla/5.0", "corr-export"),
            reader ?? new CustomerDirectoryExportReader(db),
            new TaxIdentifierCipherReader(db),
            new PlainProtector(),
            new NoStaffNames(),
            new AesZipCsvArchive(),
            _store,
            new CustomerAuditWriter(db),
            db,
            CancellationToken.None
        );

    private Task<Result<FullTaxIdExportFile>> DownloadAsync(CustomerDbContext db, string token) =>
        DownloadFullTaxIdExportHandler.Handle(
            new DownloadFullTaxIdExportCommand(token, "203.0.113.7", "Mozilla/5.0", "corr-download"),
            _store,
            new CustomerAuditWriter(db),
            db,
            CancellationToken.None
        );

    private static string ReadCsv(byte[] content, string password)
    {
        using var zip = new ZipFile(new MemoryStream(content)) { Password = password };
        using var reader = new StreamReader(zip.GetInputStream(zip[0]));
        return reader.ReadToEnd();
    }

    private static CustomerDbContext NewContext() => CustomerAdminSummaryTests.CreateContext(Guid.NewGuid().ToString());

    private static async Task SeedAsync(
        CustomerDbContext db,
        Guid tenantId,
        string firstName,
        FiscalSubjectKind kind,
        string taxIdentifier,
        string? storedAs = null
    )
    {
        var customer = DomainCustomer
            .Register(
                tenantId,
                CustomerKind.Individual,
                PersonalName.Create(firstName, "Client").Value,
                null,
                EmailAddress.Create($"{firstName.ToLowerInvariant()}@example.test").Value,
                PhoneNumber.Create("+15551234567").Value,
                Language.En,
                Admin
            )
            .Value;
        Assert.True(
            customer
                .SetFiscalProfile(
                    kind,
                    Encoding.UTF8.GetBytes(storedAs ?? taxIdentifier),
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

    private static async Task SeedRelationAsync(
        CustomerDbContext db,
        string clientFirstName,
        string firstName,
        RelationshipKind kind,
        RelationPurpose purposes,
        string taxIdentifier
    )
    {
        var customer = await db
            .Customers.IgnoreQueryFilters()
            .Include(c => c.Relations)
            .SingleAsync(c => c.DisplayName == clientFirstName + " Client");
        var relation = customer
            .AddRelation(kind, purposes, PersonalName.Create(firstName, "Client").Value, null, null, null, null, Admin)
            .Value;
        db.Add(relation);
        await db.SaveChangesAsync();
        Assert.True(
            customer
                .SetRelationFiscalProfile(
                    relation.Id,
                    kind == RelationshipKind.Spouse ? TaxRelationshipRole.Spouse : TaxRelationshipRole.Dependent,
                    Encoding.UTF8.GetBytes(taxIdentifier),
                    taxIdentifier,
                    taxIdentifier[^4..],
                    2025,
                    purposes.HasFlag(RelationPurpose.Dependent),
                    true,
                    Admin
                )
                .IsSuccess
        );
        db.Add(relation.FiscalProfile!);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
    }

    private sealed class MemoryStore : IFullTaxIdExportStore
    {
        public Dictionary<string, (FullTaxIdExportFile File, TimeSpan Lifetime)> Files { get; } = [];

        public Task SaveAsync(string tokenHash, FullTaxIdExportFile file, TimeSpan lifetime, CancellationToken ct)
        {
            Files[tokenHash] = (file, lifetime);
            return Task.CompletedTask;
        }

        public Task<FullTaxIdExportFile?> FindAsync(string tokenHash, CancellationToken ct) =>
            Task.FromResult(Files.TryGetValue(tokenHash, out var saved) ? saved.File : null);
    }

    private sealed class NoStaffNames : IStaffNameDirectory
    {
        public Task<IReadOnlyDictionary<Guid, string>> GetNamesAsync(Guid tenantId, CancellationToken ct) =>
            Task.FromResult<IReadOnlyDictionary<Guid, string>>(new Dictionary<Guid, string>());
    }

    private sealed class PlainProtector : ISensitiveDataProtector
    {
        public byte[] Protect(string plainText) => Encoding.UTF8.GetBytes(plainText);

        public string Unprotect(byte[] cipher) =>
            Encoding.UTF8.GetString(cipher) is var text && text == "broken"
                ? throw new System.Security.Cryptography.CryptographicException("tag mismatch")
                : text;

        public string ComputeBlindIndex(string plainText, Guid tenantId) => plainText;

        public IReadOnlyCollection<string> ComputeBlindIndexCandidates(string plainText, Guid tenantId) => [plainText];

        public short CurrentKeyVersion => 1;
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
}
