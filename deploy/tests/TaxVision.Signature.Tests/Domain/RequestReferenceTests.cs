using TaxVision.Signature.Domain.Requests;
using TaxVision.Signature.Domain.Requests.ValueObjects;

namespace TaxVision.Signature.Tests.Domain;

/// <summary>ID público y legible de la solicitud: el del correo, el certificado y la verificación.</summary>
public sealed class RequestReferenceTests
{
    [Fact]
    public void New_reference_is_SR_and_two_groups_of_four_readable_characters()
    {
        var reference = RequestReference.New();

        Assert.Matches("^SR-[0-9ABCDEFGHJKMNPQRSTVWXYZ]{4}-[0-9ABCDEFGHJKMNPQRSTVWXYZ]{4}$", reference.Value);
    }

    [Fact]
    public void Reference_typed_in_lowercase_is_accepted() =>
        Assert.Equal("SR-7K3M-9QXA", RequestReference.Create(" sr-7k3m-9qxa ").Value.Value);

    [Theory]
    [InlineData("SR-7K3M9QXA")]
    [InlineData("SR-7K3M-9QXI")]
    [InlineData("XX-7K3M-9QXA")]
    [InlineData("")]
    public void Malformed_reference_is_rejected(string value) =>
        Assert.Equal("Signature.Request.ReferenceInvalid", RequestReference.Create(value).Error.Code);

    [Fact]
    public void New_request_gets_its_public_reference_and_shows_it()
    {
        var request = SignatureRequest
            .CreateDraft(
                TestSignatureLimits.Default,
                Guid.NewGuid(),
                Guid.NewGuid(),
                "Letter",
                null,
                "Fiscal",
                72,
                false,
                false,
                true
            )
            .Value;

        Assert.NotNull(request.PublicReference);
        Assert.Equal(request.PublicReference!.Value, request.DisplayReference);
    }

    [Fact]
    public void Legacy_reference_is_the_short_id_the_old_certificate_printed() =>
        Assert.Equal("0123456789AB", RequestReference.LegacyFor(Guid.Parse("01234567-89ab-cdef-0123-456789abcdef")));
}
