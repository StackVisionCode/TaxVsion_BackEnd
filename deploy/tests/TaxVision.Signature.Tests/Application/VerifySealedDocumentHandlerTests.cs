using System.Reflection;
using TaxVision.Signature.Application.Abstractions;
using TaxVision.Signature.Application.Verification;
using TaxVision.Signature.Domain.Requests;

namespace TaxVision.Signature.Tests.Application;

/// <summary>
/// Verificación pública por subdominio: solo responde «verificado» si esa oficina selló ese archivo exacto; lo
/// demás (no existe, otra oficina, host sin oficina) recibe la misma respuesta vacía.
/// </summary>
public sealed class VerifySealedDocumentHandlerTests
{
    private static readonly Guid Office = Guid.NewGuid();
    private static readonly string SealedHash = new('c', 64);
    private static readonly DateTime SealedAt = new(2026, 11, 30, 15, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task Sealed_hash_of_the_office_is_verified_with_office_date_reference_and_level()
    {
        var response = await VerifyAsync(Office, SealedHash);

        Assert.Equal(VerifySealedDocumentResponse.VerifiedStatus, response.Status);
        Assert.Equal("Manfer Tax", response.OfficeName);
        Assert.Equal(SealedAt, response.SealedAtUtc);
        Assert.Equal("SR-7K3M-9QXA", response.RequestReference);
        Assert.Equal("BaselineT", response.SealLevel);
    }

    [Fact]
    public async Task Uppercase_and_spaces_in_the_hash_are_accepted()
    {
        var typed = "  " + SealedHash.ToUpperInvariant().Insert(32, " ") + " ";

        var response = await VerifyAsync(Office, typed);

        Assert.Equal(VerifySealedDocumentResponse.VerifiedStatus, response.Status);
    }

    [Fact]
    public async Task Unknown_hash_is_not_recognized() =>
        Assert.Equal(VerifySealedDocumentResponse.NotRecognized, await VerifyAsync(Office, new string('d', 64)));

    [Fact]
    public async Task Hash_sealed_by_another_office_gets_the_same_answer_as_an_unknown_one()
    {
        var otherOffice = await VerifyAsync(Guid.NewGuid(), SealedHash);
        var unknown = await VerifyAsync(Office, new string('d', 64));

        Assert.Equal(unknown, otherOffice);
    }

    [Fact]
    public async Task Host_without_an_office_is_not_recognized_and_nothing_is_looked_up()
    {
        var lookup = new OneSealedDocument();

        var result = await VerifySealedDocumentHandler.Handle(
            new VerifySealedDocumentQuery(null, SealedHash),
            lookup,
            CancellationToken.None
        );

        Assert.Equal(VerifySealedDocumentResponse.NotRecognized, result.Value);
        Assert.Equal(0, lookup.Calls);
    }

    [Theory]
    [InlineData("")]
    [InlineData("abc")]
    [InlineData("SR-7K3M-9QXA")]
    [InlineData("zzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzz")]
    public async Task Malformed_hash_is_rejected(string sha256)
    {
        var result = await VerifySealedDocumentHandler.Handle(
            new VerifySealedDocumentQuery(Office, sha256),
            new OneSealedDocument(),
            CancellationToken.None
        );

        Assert.Equal("Signature.Verify.HashInvalid", result.Error.Code);
    }

    [Fact]
    public void Response_exposes_no_title_no_signers_and_no_internal_ids()
    {
        var properties = typeof(VerifySealedDocumentResponse).GetProperties(
            BindingFlags.Public | BindingFlags.Instance
        );

        Assert.Equal(
            ["Status", "OfficeName", "SealedAtUtc", "RequestReference", "SealLevel"],
            properties.Select(property => property.Name)
        );
        Assert.DoesNotContain(
            properties,
            property => property.PropertyType == typeof(Guid) || property.PropertyType == typeof(Guid?)
        );
    }

    // ------------------------------------------------------------------

    private static async Task<VerifySealedDocumentResponse> VerifyAsync(Guid hostTenantId, string sha256)
    {
        var result = await VerifySealedDocumentHandler.Handle(
            new VerifySealedDocumentQuery(hostTenantId, sha256),
            new OneSealedDocument(),
            CancellationToken.None
        );
        Assert.True(result.IsSuccess);
        return result.Value;
    }

    // Una sola oficina con un solo documento sellado: la búsqueda filtra por oficina y por hash exacto.
    private sealed class OneSealedDocument : ISealedDocumentLookup
    {
        public int Calls { get; private set; }

        public Task<SealedDocumentMatch?> FindSealedAsync(Guid tenantId, string sealedSha256, CancellationToken ct)
        {
            Calls++;
            return Task.FromResult(
                tenantId == Office && sealedSha256 == SealedHash
                    ? new SealedDocumentMatch("Manfer Tax", SealedAt, "SR-7K3M-9QXA", SealLevel.BaselineT)
                    : null
            );
        }
    }
}
