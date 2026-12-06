namespace TaxVision.Auth.Application.Platform.Attestations;

/// <summary>Acciones del aviso en la auditoría de plataforma. Ni el texto ni el nombre escrito viajan en ella.</summary>
public static class OperatorAttestationAudit
{
    public const string NoticeResource = "OperatorNotice";
    public const string AttestationResource = "OperatorAttestation";

    public const string Drafted = "operator_notice.drafted";
    public const string Published = "operator_notice.published";
    public const string Signed = "operator.attestation.signed";
    public const string Reminded = "operator.attestation.reminded";
    public const string LocationCorrected = "operator.attestation.location_corrected";
}
