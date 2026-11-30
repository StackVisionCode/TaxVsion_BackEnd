using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using TaxVision.Signature.Domain.Projections;
using TaxVision.Signature.Domain.Requests;
using TaxVision.Signature.Infrastructure.Persistence;
using TaxVision.Signature.Infrastructure.Verification;
using TaxVision.Signature.Tests.Delivery;

namespace TaxVision.Signature.Tests.Integration;

/// <summary>
/// Verificación pública contra el SQL Server real y sin sesión: busca el «Sealed SHA-256» solo entre los documentos
/// de la oficina del subdominio; el mismo hash sellado por otra oficina no se ve.
/// </summary>
public sealed class SealedDocumentLookupIntegrationTests
{
    private static readonly string SealedHash = new('b', 64);

    [Fact]
    public async Task Sealed_document_of_the_office_is_found_with_its_office_name_and_reference()
    {
        var request = Sealed();
        await SeedAsync(request, "Manfer Tax");
        await using var db = AnonymousContext();

        var match = await new SealedDocumentLookup(db).FindSealedAsync(request.TenantId, SealedHash, default);

        Assert.NotNull(match);
        Assert.Equal("Manfer Tax", match.OfficeName);
        Assert.Equal(request.PublicReference!.Value, match.RequestReference);
        Assert.Equal(DateTimeKind.Utc, match.SealedAtUtc.Kind);
    }

    [Fact]
    public async Task Same_hash_sealed_by_another_office_is_not_found()
    {
        var other = Sealed();
        await SeedAsync(other, "Other office");
        await using var db = AnonymousContext();

        Assert.Null(await new SealedDocumentLookup(db).FindSealedAsync(Guid.NewGuid(), SealedHash, default));
    }

    [Fact]
    public async Task Original_hash_is_not_a_sealed_document()
    {
        var request = Sealed();
        await SeedAsync(request, "Manfer Tax");
        await using var db = AnonymousContext();

        Assert.Null(await new SealedDocumentLookup(db).FindSealedAsync(request.TenantId, new string('a', 64), default));
    }

    private static SignatureRequest Sealed() =>
        new DeliveryTestKit(sendCertificate: false, certificateMode: CertificateGenerationMode.SingleForRequest)
            .Seal()
            .Request;

    private static async Task SeedAsync(SignatureRequest request, string officeName)
    {
        await using var db = Context(request.TenantId, hasTenant: true);
        var branding = TenantBrandingRef.Create(request.TenantId, DateTime.UtcNow);
        branding.SetOfficeName(officeName, DateTime.UtcNow);
        db.TenantBrandingRefs.Add(branding);
        db.SignatureRequests.Add(request);
        await db.SaveChangesAsync();
    }

    // Como en el endpoint público: sin tenant en el contexto.
    private static SignatureDbContext AnonymousContext() => Context(Guid.Empty, hasTenant: false);

    private static SignatureDbContext Context(Guid tenantId, bool hasTenant) =>
        new(
            new DbContextOptionsBuilder<SignatureDbContext>()
                .UseSqlServer(SignatureTestDatabase.ConnectionString)
                .Options,
            new FixedTenant(tenantId, hasTenant)
        );

    private sealed class FixedTenant(Guid tenantId, bool hasTenant) : ITenantContext
    {
        public Guid TenantId => tenantId;
        public bool HasTenant => hasTenant;

        public void SetTenant(Guid id) { }
    }
}
