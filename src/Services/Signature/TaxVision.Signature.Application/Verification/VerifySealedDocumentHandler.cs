using BuildingBlocks.Results;
using TaxVision.Signature.Application.Abstractions;
using TaxVision.Signature.Domain.Requests.ValueObjects;

namespace TaxVision.Signature.Application.Verification;

/// <summary>Verificación pública: compara el hash con el «Sealed SHA-256» de los documentos de esa oficina.</summary>
public static class VerifySealedDocumentHandler
{
    public static readonly Error HashInvalid = new(
        "Signature.Verify.HashInvalid",
        "Send the SHA-256 of the file: 64 hexadecimal characters."
    );

    public static async Task<Result<VerifySealedDocumentResponse>> Handle(
        VerifySealedDocumentQuery query,
        ISealedDocumentLookup lookup,
        CancellationToken ct
    )
    {
        var hash = DocumentHash.Create(Normalize(query.Sha256));
        if (hash.IsFailure)
            return Result.Failure<VerifySealedDocumentResponse>(HashInvalid);

        // Sin oficina en el host no hay dónde buscar: la misma respuesta que un archivo desconocido.
        if (query.HostTenantId is not { } tenantId)
            return Result.Success(VerifySealedDocumentResponse.NotRecognized);

        var match = await lookup.FindSealedAsync(tenantId, hash.Value.Value, ct);
        return Result.Success(match is null ? VerifySealedDocumentResponse.NotRecognized : Verified(match));
    }

    // Acepta mayúsculas y espacios de un hash copiado a mano.
    private static string Normalize(string? sha256) =>
        string.Concat((sha256 ?? string.Empty).Where(c => !char.IsWhiteSpace(c))).ToLowerInvariant();

    private static VerifySealedDocumentResponse Verified(SealedDocumentMatch match) =>
        new(
            VerifySealedDocumentResponse.VerifiedStatus,
            match.OfficeName,
            match.SealedAtUtc,
            match.RequestReference,
            match.SealLevel?.ToString()
        );
}
