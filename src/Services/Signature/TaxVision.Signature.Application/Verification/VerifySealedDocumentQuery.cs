namespace TaxVision.Signature.Application.Verification;

/// <summary>
/// ¿Esta oficina selló un archivo con este SHA-256? La oficina sale del subdominio (null si el host no es de una
/// oficina); el hash lo calcula el navegador y el archivo nunca se sube.
/// </summary>
public sealed record VerifySealedDocumentQuery(Guid? HostTenantId, string Sha256);

/// <summary>
/// Respuesta mínima y sin datos personales. <c>Verified</c> trae oficina, fecha, ID público y nivel;
/// <c>NotRecognized</c> no trae nada y es igual para «no existe» y «es de otra oficina».
/// </summary>
public sealed record VerifySealedDocumentResponse(
    string Status,
    string? OfficeName = null,
    DateTime? SealedAtUtc = null,
    string? RequestReference = null,
    string? SealLevel = null
)
{
    public const string VerifiedStatus = "Verified";
    public const string NotRecognizedStatus = "NotRecognized";

    public static VerifySealedDocumentResponse NotRecognized { get; } = new(NotRecognizedStatus);
}
