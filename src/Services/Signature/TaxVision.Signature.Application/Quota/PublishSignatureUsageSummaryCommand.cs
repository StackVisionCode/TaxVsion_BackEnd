namespace TaxVision.Signature.Application.Quota;

/// <summary>
/// Publica el uso de solicitudes de firma de la oficina sin regular. Con período: puesta al día de la regulación (el
/// contador tal como está). Sin período: republicación del período en curso (al vencer reservas y una vez al día),
/// para que <c>me/usage</c> se corrija si se perdió un evento. Subscription descarta la secuencia ya vista.
/// </summary>
public sealed record PublishSignatureUsageSummaryCommand(
    Guid TenantId,
    string? PeriodKey = null,
    DateTime? PeriodStartUtc = null,
    DateTime? PeriodEndUtc = null
);
