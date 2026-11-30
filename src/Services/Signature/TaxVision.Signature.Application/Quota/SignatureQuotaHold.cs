using BuildingBlocks.Quotas;

namespace TaxVision.Signature.Application.Quota;

/// <summary>
/// La unidad apartada para un envío o un programado. <see cref="Opened"/> = esta llamada abrió la reserva (si la
/// operación no sale se devuelve). <see cref="Previous"/> = período de la reserva que se soltó al reprogramar.
/// <see cref="Period"/> null = cuota apagada o solicitud que ya no se puede enviar.
/// </summary>
public sealed record SignatureQuotaHold(
    Guid TenantId,
    Guid SignatureRequestId,
    bool Opened,
    UsagePeriod? Period,
    long? Limit,
    UsagePeriod? Previous = null
)
{
    public bool Tracked => Period is not null;

    public static SignatureQuotaHold Untracked(Guid tenantId, Guid requestId) =>
        new(tenantId, requestId, false, null, null);
}
