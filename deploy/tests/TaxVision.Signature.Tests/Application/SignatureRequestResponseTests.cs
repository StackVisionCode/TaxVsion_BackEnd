using System.Text.Json;
using TaxVision.Signature.Application.Requests;
using TaxVision.Signature.Domain.Requests;
using TaxVision.Signature.Domain.Requests.ValueObjects;

namespace TaxVision.Signature.Tests.Application;

/// <summary>
/// Al reabrir un borrador, el editor muestra los datos 8879 del preparador ya guardados: nombre, título y el
/// PTIN/EFIN enmascarado. El identificador completo nunca sale en la respuesta.
/// </summary>
public sealed class SignatureRequestResponseTests
{
    [Fact]
    public void The_saved_preparer_comes_back_masked()
    {
        var draft = NewDraft();
        draft.SetPreparer(PreparerInfo.Create("P12345678", "Carlos Castillo", "Tax Preparer").Value);

        var response = SignatureRequestResponse.From(draft);

        Assert.Equal("Carlos Castillo", response.PreparerDisplayName);
        Assert.Equal("Tax Preparer", response.PreparerTitleLabel);
        Assert.Equal("P••••5678", response.PreparerMaskedIdentifier);
        Assert.DoesNotContain("P12345678", JsonSerializer.Serialize(response));
    }

    [Fact]
    public void Without_preparer_there_is_nothing_to_show()
    {
        var response = SignatureRequestResponse.From(NewDraft());

        Assert.Null(response.PreparerTitleLabel);
        Assert.Null(response.PreparerMaskedIdentifier);
    }

    [Fact]
    public void Document_response_exposes_the_seal_level()
    {
        var request = NewSealedRequest(SealLevel.BaselineT);

        var response = SignatureRequestResponse.From(request);

        Assert.Equal("BaselineT", Assert.Single(response.Documents).SealLevel);
    }

    [Fact]
    public void Document_response_exposes_the_applied_mode_and_skipped_pages()
    {
        var response = SignatureRequestResponse.From(NewSealedRequest(SealLevel.BaselineB));

        var document = Assert.Single(response.Documents);
        Assert.Equal("Compact", document.AppliedFooterMode);
        Assert.Equal(1, document.FooterSkippedPages);
    }

    [Fact]
    public void Document_response_exposes_the_footer_mode_and_the_form_hint()
    {
        var draft = NewDraft();
        var document = draft.Documents.Single();
        draft.SetDocumentFooterMode(document.Id, FooterMode.Compact);
        draft.AttachVerifiedDocument(
            document.Id,
            VerifiedDocument.Create(TestOriginal.Hash, 1, OfficialFormHint.Form1040Family).Value
        );

        var response = Assert.Single(SignatureRequestResponse.From(draft).Documents);

        Assert.Equal("Compact", response.FooterMode);
        Assert.Equal("Form1040Family", response.FormHint);
    }

    [Fact]
    public void Response_exposes_the_public_request_reference()
    {
        var draft = NewDraft();

        Assert.Equal(draft.PublicReference!.Value, SignatureRequestResponse.From(draft).PublicReference);
    }

    // Una solicitud con un firmante que ya firmó y su documento sellado.
    private static SignatureRequest NewSealedRequest(SealLevel level)
    {
        var request = NewDraft();
        var document = request.Documents.Single();
        var signer = request
            .AddSigner(
                TestSignatureLimits.Default,
                SignerEmail.Create("s@example.com").Value,
                SignerFullName.Create("Some Name").Value,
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
            false
        );
        request.AttachVerifiedDocument(
            document.Id,
            VerifiedDocument.Create(DocumentHash.Create(new string('a', 64)).Value, 1).Value
        );
        request.Send(DateTime.UtcNow);
        request.MarkSignerSigned(signer.Id, DateTime.UtcNow, null, null);
        request.MarkDocumentSealed(
            document.Id,
            Guid.NewGuid(),
            DocumentHash.Create(new string('b', 64)).Value,
            DateTime.UtcNow,
            level,
            FooterMode.Compact,
            1
        );
        return request;
    }

    private static SignatureRequest NewDraft() =>
        SignatureRequest
            .CreateDraft(
                TestSignatureLimits.Default,
                tenantId: Guid.NewGuid(),
                createdByUserId: Guid.NewGuid(),
                title: "Preparer details",
                description: null,
                category: "ConsentToDisclose",
                originalFileId: Guid.NewGuid(),
                tokenExpirationHours: 72,
                requiresSequentialSigning: false,
                requiresConsent: false,
                generateCertificate: false
            )
            .Value;
}
