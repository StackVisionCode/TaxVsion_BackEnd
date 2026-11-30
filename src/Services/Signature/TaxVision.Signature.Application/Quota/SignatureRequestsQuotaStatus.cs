namespace TaxVision.Signature.Application.Quota;

/// <summary>
/// Uso del período en curso para el CRM. <see cref="State"/>: <c>Limited</c> o <c>Unlimited</c>. <see cref="Used"/>
/// incluye las reservas de los programados del período. <see cref="Enforced"/> = agotarse deniega enviar y programar.
/// </summary>
public sealed record SignatureRequestsQuotaStatus(
    string State,
    long? Limit,
    long Used,
    long? Remaining,
    DateTime? ResetsAtUtc,
    bool Enforced
);
