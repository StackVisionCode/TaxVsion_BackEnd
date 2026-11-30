namespace BuildingBlocks.Quotas;

/// <summary>
/// Respuesta de <see cref="IQuotaLedger.TryReserveAsync"/>. <see cref="LimitExceeded"/> es verdadero si se pasó del
/// límite: con <see cref="QuotaReserveDecision.Exceeded"/> en modo Enforce, o reservado igualmente en modo Measure
/// (lo que habría denegado). El servicio traduce Exceeded a su propio código de error.
/// </summary>
public sealed record QuotaReservationOutcome(
    QuotaReserveDecision Decision,
    QuotaUsage Usage,
    long? Limit,
    bool LimitExceeded,
    QuotaReservationStatus? ReservationStatus
)
{
    public bool IsAllowed => Decision != QuotaReserveDecision.Exceeded;
}
