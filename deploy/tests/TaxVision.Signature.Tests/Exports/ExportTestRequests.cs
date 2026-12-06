using TaxVision.Signature.Domain.Requests;
using TaxVision.Signature.Domain.Requests.ValueObjects;

namespace TaxVision.Signature.Tests.Exports;

/// <summary>Solicitudes de prueba para la exportación: completadas (selladas o no) y en curso con un documento sellado.</summary>
internal static class ExportTestRequests
{
    public static SignatureRequest Completed(Guid tenantId, DateTime atUtc, int documents = 1, bool seal = true)
    {
        var request = Draft(tenantId, documents);
        var signer = AddSigner(request, "ana@example.com", "Ana Perez");
        foreach (var document in request.Documents)
            Place(request, signer, document);
        Assert.True(request.Send(atUtc).IsSuccess);
        Assert.True(request.MarkSignerSigned(signer.Id, atUtc, null, null).IsSuccess);
        Assert.Equal(SignatureRequestStatus.Completed, request.Status);
        if (seal)
            foreach (var document in request.Documents)
                Seal(request, document, atUtc);
        return request;
    }

    /// <summary>Uno de dos firmantes firmó: su documento quedó sellado pero la solicitud sigue en curso.</summary>
    public static SignatureRequest InProgressWithSealedDocument(Guid tenantId, DateTime atUtc)
    {
        var request = Draft(tenantId, documents: 2);
        var first = AddSigner(request, "ana@example.com", "Ana Perez");
        var second = AddSigner(request, "luis@example.com", "Luis Gomez");
        Place(request, first, request.Documents[0]);
        Place(request, second, request.Documents[1]);
        Assert.True(request.Send(atUtc).IsSuccess);
        Assert.True(request.MarkSignerSigned(first.Id, atUtc, null, null).IsSuccess);
        Seal(request, request.Documents[0], atUtc);
        Assert.Equal(SignatureRequestStatus.InProgress, request.Status);
        return request;
    }

    private static SignatureRequest Draft(Guid tenantId, int documents)
    {
        var request = SignatureRequest
            .CreateDraft(
                TestSignatureLimits.Default,
                tenantId,
                Guid.NewGuid(),
                "2025 filing package",
                null,
                "Fiscal",
                72,
                false,
                false,
                generateCertificate: false
            )
            .Value;
        for (var i = 1; i <= documents; i++)
            request.AddDocument(TestSignatureLimits.Default, Guid.NewGuid(), $"Return {i}");
        foreach (var document in request.Documents)
            request.AttachVerifiedDocument(
                document.Id,
                VerifiedDocument.Create(DocumentHash.Create(new string('a', 64)).Value, 3).Value
            );
        return request;
    }

    private static Signer AddSigner(SignatureRequest request, string email, string name) =>
        request
            .AddSigner(
                TestSignatureLimits.Default,
                SignerEmail.Create(email).Value,
                SignerFullName.Create(name).Value,
                null
            )
            .Value;

    private static void Place(SignatureRequest request, Signer signer, RequestDocument document) =>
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

    private static void Seal(SignatureRequest request, RequestDocument document, DateTime atUtc) =>
        Assert.True(
            request
                .MarkDocumentSealed(document.Id, Guid.NewGuid(), DocumentHash.Create(new string('b', 64)).Value, atUtc)
                .IsSuccess
        );
}
