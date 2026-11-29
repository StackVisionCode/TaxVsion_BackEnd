namespace TaxVision.Signature.Infrastructure.Sealing;

/// <summary>Estado del sello que gobierna los textos del Certificate of Completion.</summary>
public enum CertificateSealState
{
    /// <summary>S0: sin firma digital válida en algún documento; solo hashes.</summary>
    Degraded = 0,

    /// <summary>S1: firma válida con un certificado autofirmado (sujeto = emisor).</summary>
    SelfIssued = 1,

    /// <summary>S2: firma válida con un certificado emitido por una CA.</summary>
    CaIssued = 2,
}
