namespace TaxVision.Signature.Domain.Requests;

/// <summary>
/// Nivel real del sello de un documento, de menor a mayor. Un documento sellado antes de existir el campo
/// queda sin nivel (<c>null</c>).
/// </summary>
public enum SealLevel
{
    /// <summary>Sin certificado de sellado: el PDF solo va estampado y con su hash registrado.</summary>
    Degraded = 0,

    /// <summary>Firma PAdES válida sin sello de tiempo.</summary>
    BaselineB = 1,

    /// <summary>Firma PAdES válida con sello de tiempo RFC 3161.</summary>
    BaselineT = 2,

    /// <summary>B-T más DSS con certificados y datos de revocación.</summary>
    BaselineLT = 3,
}
