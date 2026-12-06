using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using TaxVision.Signature.Application.Abstractions;
using TaxVision.Signature.Application.Exports;
using TaxVision.Signature.Domain.Requests;
using TaxVision.Signature.Infrastructure.Exports;
using TaxVision.Signature.Infrastructure.Persistence;

namespace TaxVision.Signature.Tests.Exports;

/// <summary>
/// ZIP de salida de la oficina: solo documentos sellados de solicitudes completadas en el rango, solo de la oficina
/// del token, con tope de rango y de cantidad. Nombres de archivo sin datos del firmante.
/// </summary>
public sealed class ListSealedDocumentsForExportQueryTests
{
    private static readonly DateTime At = new(2026, 6, 15, 12, 0, 0, DateTimeKind.Utc);
    private readonly Guid _tenantId = Guid.NewGuid();

    [Fact]
    public async Task Only_completed_and_sealed()
    {
        var included = ExportTestRequests.Completed(_tenantId, At, documents: 2);
        var unsealed = ExportTestRequests.Completed(_tenantId, At, seal: false);
        var inProgress = ExportTestRequests.InProgressWithSealedDocument(_tenantId, At);
        await using var db = await SeedAsync(included, unsealed, inProgress);

        var result = await HandleAsync(db, Query(_tenantId));

        Assert.True(result.IsSuccess);
        Assert.Equal(2, result.Value.Documents.Count);
        Assert.All(result.Value.Documents, document => Assert.Equal(included.Id, document.RequestId));
        Assert.Equal(
            included.Documents.Select(document => document.SealedFileId!.Value).OrderBy(id => id),
            result.Value.Documents.Select(document => document.SealedFileId).OrderBy(id => id)
        );
        Assert.Equal([included.Id], result.Value.RequestIds);
    }

    [Fact]
    public async Task Only_the_token_tenant()
    {
        var mine = ExportTestRequests.Completed(_tenantId, At);
        var other = ExportTestRequests.Completed(Guid.NewGuid(), At);
        await using var db = await SeedAsync(mine, other);

        var result = await HandleAsync(db, Query(_tenantId));

        var document = Assert.Single(result.Value.Documents);
        Assert.Equal(mine.Id, document.RequestId);
    }

    [Fact]
    public async Task Only_inside_the_range()
    {
        var inside = ExportTestRequests.Completed(_tenantId, At);
        var before = ExportTestRequests.Completed(_tenantId, At.AddDays(-40));
        await using var db = await SeedAsync(inside, before);

        var result = await HandleAsync(
            db,
            new ListSealedDocumentsForExportQuery(_tenantId, At.AddDays(-1), At.AddDays(1))
        );

        Assert.Equal(inside.Id, Assert.Single(result.Value.Documents).RequestId);
    }

    [Fact]
    public async Task Caps_range_and_count()
    {
        var overRange = await ListSealedDocumentsForExportHandler.Handle(
            new ListSealedDocumentsForExportQuery(_tenantId, At.AddMonths(-12).AddDays(-1), At),
            new FixedReader([]),
            default
        );
        Assert.Equal("Export.TooLarge", overRange.Error.Code);

        var reversed = await ListSealedDocumentsForExportHandler.Handle(
            new ListSealedDocumentsForExportQuery(_tenantId, At, At.AddDays(-1)),
            new FixedReader([]),
            default
        );
        Assert.Equal("Export.InvalidRange", reversed.Error.Code);

        var reader = new FixedReader(Rows(SignedDocumentsExportLimits.MaxDocuments + 1));
        var overCount = await ListSealedDocumentsForExportHandler.Handle(Query(_tenantId), reader, default);
        Assert.Equal("Export.TooLarge", overCount.Error.Code);
        Assert.Equal(SignedDocumentsExportLimits.MaxDocuments + 1, reader.RequestedTake);

        var atCap = await ListSealedDocumentsForExportHandler.Handle(
            Query(_tenantId),
            new FixedReader(Rows(SignedDocumentsExportLimits.MaxDocuments)),
            default
        );
        Assert.Equal(SignedDocumentsExportLimits.MaxDocuments, atCap.Value.Documents.Count);

        var twelveMonths = await ListSealedDocumentsForExportHandler.Handle(
            new ListSealedDocumentsForExportQuery(_tenantId, At.AddMonths(-12), At),
            new FixedReader([]),
            default
        );
        Assert.True(twelveMonths.IsSuccess);
    }

    [Fact]
    public async Task Entry_names_are_sanitized_and_carry_no_signer_data()
    {
        var request = ExportTestRequests.Completed(_tenantId, At, documents: 2);
        await using var db = await SeedAsync(request);

        var result = await HandleAsync(db, Query(_tenantId));

        var reference = request.PublicReference!.Value;
        Assert.Equal(
            [$"2026-06-15_{reference}_01.pdf", $"2026-06-15_{reference}_02.pdf"],
            result.Value.Documents.Select(document => document.EntryName)
        );
        Assert.All(
            result.Value.Documents,
            document =>
            {
                Assert.Matches("^[A-Za-z0-9._-]+$", document.EntryName);
                Assert.DoesNotContain("Ana", document.EntryName, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("@", document.EntryName);
            }
        );
    }

    private static ListSealedDocumentsForExportQuery Query(Guid tenantId) =>
        new(tenantId, At.AddDays(-1), At.AddDays(1));

    private static Task<BuildingBlocks.Results.Result<SealedDocumentsExport>> HandleAsync(
        SignatureDbContext db,
        ListSealedDocumentsForExportQuery query
    ) => ListSealedDocumentsForExportHandler.Handle(query, new SealedDocumentsExportReader(db), default);

    private static IReadOnlyList<SealedDocumentExportRow> Rows(int count) =>
        Enumerable
            .Range(1, count)
            .Select(i => new SealedDocumentExportRow(
                Guid.NewGuid(),
                "SR-ABCD-EFGH",
                "Package",
                Guid.NewGuid(),
                1,
                "Return",
                Guid.NewGuid(),
                At
            ))
            .ToList();

    private async Task<SignatureDbContext> SeedAsync(params SignatureRequest[] requests)
    {
        var db = new SignatureDbContext(
            new DbContextOptionsBuilder<SignatureDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options,
            new FixedTenant(_tenantId)
        );
        db.SignatureRequests.AddRange(requests);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        return db;
    }

    private sealed class FixedReader(IReadOnlyList<SealedDocumentExportRow> rows) : ISealedDocumentsExportReader
    {
        public int? RequestedTake { get; private set; }

        public Task<IReadOnlyList<SealedDocumentExportRow>> ListAsync(
            Guid tenantId,
            DateTime fromUtc,
            DateTime toUtc,
            int take,
            CancellationToken ct
        )
        {
            RequestedTake = take;
            return Task.FromResult<IReadOnlyList<SealedDocumentExportRow>>(rows.Take(take).ToList());
        }
    }

    private sealed class FixedTenant(Guid tenantId) : ITenantContext
    {
        public Guid TenantId => tenantId;
        public bool HasTenant => true;

        public void SetTenant(Guid id) { }
    }
}
