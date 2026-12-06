using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using TaxVision.Signature.Domain.Requests;
using TaxVision.Signature.Domain.Requests.ValueObjects;
using TaxVision.Signature.Infrastructure.Persistence;
using TaxVision.Signature.Infrastructure.Persistence.Queries;

namespace TaxVision.Signature.Tests.Integration;

/// <summary>
/// Sellados fallidos contra el SQL Server real: lee cross-tenant con el filtro explícito y cuenta documentos sin
/// sellar. Tenants propios y limpieza por TenantId.
/// </summary>
public sealed class FailedSealsReaderIntegrationTests : IAsyncLifetime
{
    private readonly Guid _tenantA = Guid.NewGuid();
    private readonly Guid _tenantB = Guid.NewGuid();

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        await using var db = NewContext(_tenantA);
        await db
            .SignatureRequests.IgnoreQueryFilters()
            .Where(r => r.TenantId == _tenantA || r.TenantId == _tenantB)
            .ExecuteDeleteAsync();
    }

    [Fact]
    public async Task Lists_failed_seals_across_tenants_and_filters_by_tenant()
    {
        var failedA = await SeedCompletedAsync(_tenantA, failed: true);
        await SeedCompletedAsync(_tenantA, failed: false);
        var failedB = await SeedCompletedAsync(_tenantB, failed: true);

        await using var db = NewContext(_tenantA);
        var reader = new FailedSealsReader(db);

        var all = await reader.ListAsync(null, 500, CancellationToken.None);
        var mine = all.Items.Where(i => i.TenantId == _tenantA || i.TenantId == _tenantB).ToList();
        Assert.Equal(2, mine.Count);
        var itemA = Assert.Single(mine, i => i.SignatureRequestId == failedA.Id);
        Assert.Equal(1, itemA.DocumentCount);
        Assert.Equal(1, itemA.UnsealedDocumentCount);
        Assert.Contains(all.ByTenant, row => row.TenantId == _tenantB && row.Count == 1);

        var onlyB = await reader.ListAsync(_tenantB, 500, CancellationToken.None);
        Assert.Equal(1, onlyB.Total);
        Assert.Equal(failedB.Id, Assert.Single(onlyB.Items).SignatureRequestId);
    }

    private async Task<SignatureRequest> SeedCompletedAsync(Guid tenantId, bool failed)
    {
        var limits = TestSignatureLimits.Default;
        var request = SignatureRequest
            .CreateDraft(limits, tenantId, Guid.NewGuid(), "Failed seal", null, "Fiscal", 72, false, false, false)
            .Value;
        var document = request.AddDocument(limits, Guid.NewGuid(), "Return").Value;
        var signer = request
            .AddSigner(
                limits,
                SignerEmail.Create("s@example.test").Value,
                SignerFullName.Create("Signer One").Value,
                null
            )
            .Value;
        Assert.True(
            request
                .PlaceField(
                    TestSignatureLimits.MaxFieldsPerSigner,
                    signer.Id,
                    document.Id,
                    SignatureFieldKind.Signature,
                    FieldPosition.Create(1, 0.1, 0.1, 0.2, 0.05).Value,
                    null,
                    true
                )
                .IsSuccess
        );
        Assert.True(
            request
                .AttachVerifiedDocument(
                    document.Id,
                    VerifiedDocument.Create(DocumentHash.Create(new string('a', 64)).Value, 5).Value
                )
                .IsSuccess
        );
        Assert.True(request.Send(DateTime.UtcNow).IsSuccess);
        Assert.True(request.MarkSignerSigned(signer.Id, DateTime.UtcNow, "127.0.0.1", "tests").IsSuccess);
        if (failed)
            request.MarkSealingFailed(DateTime.UtcNow);

        await using var db = NewContext(tenantId);
        db.SignatureRequests.Add(request);
        await db.SaveChangesAsync();
        return request;
    }

    private static SignatureDbContext NewContext(Guid tenantId) =>
        new(
            new DbContextOptionsBuilder<SignatureDbContext>()
                .UseSqlServer(SignatureTestDatabase.ConnectionString)
                .Options,
            new FixedTenant(tenantId)
        );

    private sealed class FixedTenant(Guid tenantId) : ITenantContext
    {
        public Guid TenantId => tenantId;
        public bool HasTenant => true;

        public void SetTenant(Guid id) { }
    }
}
