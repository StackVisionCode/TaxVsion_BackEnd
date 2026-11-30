namespace TaxVision.Signature.Application.Abstractions.Sealing;

/// <summary>
/// Motor de sellado: recibe el PDF original + los campos ya validados y devuelve el
/// PDF con las firmas estampadas. No accede a almacenamiento; la firma sí llama por red al
/// servicio de sello de tiempo y, con un certificado de una CA, a los de revocación (B-LT).
/// Puede reemplazarse con distintas implementaciones (PdfSharp por defecto, etc.).
/// </summary>
public interface IDocumentSealingEngine
{
    SealingResult Seal(SealingRequest request);

    /// <summary>
    /// Metadatos públicos del certificado con que se sella, o null si el sellado CMS está degradado
    /// (sin certificado). Alimenta el panel "Digital seal" del Certificate of Completion.
    /// </summary>
    CertificateSealInfo? DescribeSealCertificate();
}
