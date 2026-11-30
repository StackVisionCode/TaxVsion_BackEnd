using TaxVision.Signature.Domain.Requests;
using TaxVision.Signature.Domain.Requests.ValueObjects;

namespace TaxVision.Signature.Tests.Domain;

/// <summary>Pie por documento: se elige antes de enviar, queda fijo después y sobrevive a reemplazar el archivo.</summary>
public sealed class RequestDocumentFooterModeTests
{
    [Fact]
    public void Footer_mode_can_be_set_before_sending()
    {
        var request = Draft();
        var document = request.Documents.Single();

        var result = request.SetDocumentFooterMode(document.Id, FooterMode.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(FooterMode.None, document.FooterMode);
    }

    [Fact]
    public void Footer_mode_chosen_when_adding_the_document_is_kept()
    {
        var request = Draft();

        var added = request.AddDocument(
            TestSignatureLimits.Default,
            Guid.NewGuid(),
            "Form 8879",
            footerMode: FooterMode.Compact
        );

        Assert.Equal(FooterMode.Compact, added.Value.FooterMode);
    }

    [Fact]
    public void Footer_mode_cannot_change_after_sending()
    {
        var request = SentRequest();
        var document = request.Documents.Single();

        var result = request.SetDocumentFooterMode(document.Id, FooterMode.None);

        Assert.True(result.IsFailure);
        Assert.Equal("Signature.Document.FooterModeLocked", result.Error.Code);
        Assert.Null(document.FooterMode);
    }

    [Fact]
    public void Replacing_the_file_keeps_the_chosen_mode()
    {
        var request = Draft();
        var document = request.Documents.Single();
        request.SetDocumentFooterMode(document.Id, FooterMode.None);

        request.ReplaceDocumentFile(document.Id, Guid.NewGuid(), newPageCount: null);

        Assert.Equal(FooterMode.None, document.FooterMode);
    }

    [Fact]
    public void Verified_document_keeps_the_form_hint_of_the_server()
    {
        var request = Draft();
        var document = request.Documents.Single();

        request.AttachVerifiedDocument(
            document.Id,
            VerifiedDocument.Create(Hash('a'), 2, OfficialFormHint.Form1040Family).Value
        );

        Assert.Equal(OfficialFormHint.Form1040Family, document.FormHint);
    }

    [Fact]
    public void Replacing_the_file_clears_the_form_hint()
    {
        var request = Draft();
        var document = request.Documents.Single();
        request.AttachVerifiedDocument(
            document.Id,
            VerifiedDocument.Create(Hash('a'), 2, OfficialFormHint.Form8453).Value
        );

        request.ReplaceDocumentFile(document.Id, Guid.NewGuid(), newPageCount: null);

        Assert.Null(document.FormHint);
    }

    // ------------------------------------------------------------------

    private static SignatureRequest SentRequest()
    {
        var request = Draft();
        var document = request.Documents.Single();
        request.AttachVerifiedDocument(document.Id, VerifiedDocument.Create(Hash('b'), 1).Value);
        var signer = request
            .AddSigner(
                TestSignatureLimits.Default,
                SignerEmail.Create("client@example.com").Value,
                SignerFullName.Create("Client One").Value,
                null
            )
            .Value;
        request.PlaceField(
            TestSignatureLimits.MaxFieldsPerSigner,
            signer.Id,
            document.Id,
            SignatureFieldKind.Signature,
            FieldPosition.Create(1, 0.1, 0.1, 0.2, 0.05).Value,
            null,
            true
        );
        Assert.True(request.Send(DateTime.UtcNow).IsSuccess);
        return request;
    }

    private static SignatureRequest Draft()
    {
        var request = SignatureRequest
            .CreateDraft(
                TestSignatureLimits.Default,
                Guid.NewGuid(),
                Guid.NewGuid(),
                "Engagement letter",
                null,
                "Fiscal",
                72,
                false,
                false,
                true
            )
            .Value;
        request.AddDocument(TestSignatureLimits.Default, Guid.NewGuid(), "Engagement letter");
        return request;
    }

    private static DocumentHash Hash(char c) => DocumentHash.Create(new string(c, 64)).Value;
}
