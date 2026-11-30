namespace TaxVision.Signature.Application.Abstractions.Sealing;

public sealed record CmsSignedPdfResult(
    byte[] SignedPdfBytes,
    byte[] CmsSignatureBytes,
    string SignerCommonName,
    string SignatureSha256,
    // true si el CMS lleva sello de tiempo RFC 3161 (PAdES B-T).
    bool HasTimestamp = false,
    // true si además se incrustó el DSS con datos de revocación (PAdES B-LT).
    bool HasLongTermValidation = false
);

/// <summary>
/// Firma un PDF con CMS/PKCS#7 (base de PAdES-B). El PDF resultante incluye la firma
/// embebida y devuelve el blob CMS separado para audit + verificación externa.
///
/// <para>
/// Es la abstracción del "sealer criptográfico". La implementación por defecto usa
/// BouncyCastle con un certificado self-signed configurado. Se puede sustituir por un
/// signer basado en HSM/Vault o por un provider comercial (DigiCert, Sectigo) sin
/// cambiar el flujo del <see cref="IDocumentSealingEngine"/>.
/// </para>
/// </summary>
public interface ICmsPdfSigner
{
    /// <summary>
    /// Firma el PDF. Si el TSA no está disponible lanza <see cref="TimestampUnavailableException"/>, salvo con
    /// <paramref name="allowWithoutTimestamp"/>: entonces firma sin sello de tiempo (B-B).
    /// </summary>
    CmsSignedPdfResult Sign(byte[] visuallySealedPdfBytes, bool allowWithoutTimestamp = false);

    /// <summary>Metadatos públicos del certificado de sellado, para el panel del Certificate of Completion.</summary>
    CertificateSealInfo DescribeCertificate();
}
