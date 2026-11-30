namespace BuildingBlocks.Quotas;

/// <summary>
/// Una reserva por operación medida; única por (oficina, clave, <see cref="OperationId"/>). Deja la traza de cada
/// operación. Solo la escribe <see cref="QuotaLedger"/>.
/// </summary>
public sealed class QuotaReservation
{
    private QuotaReservation() { }

    public Guid TenantId { get; private set; }
    public string Key { get; private set; } = string.Empty;
    public string OperationId { get; private set; } = string.Empty;
    public string PeriodKey { get; private set; } = string.Empty;
    public long Amount { get; private set; }
    public long? CommittedAmount { get; private set; }
    public QuotaReservationStatus Status { get; private set; }
    public DateTime? ExpiresAtUtc { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime? ClosedAtUtc { get; private set; }

    /// <summary>Cerrada sin haberse confirmado nunca: la operación puede volver a reservar.</summary>
    internal bool IsReopenable =>
        (Status is QuotaReservationStatus.Released or QuotaReservationStatus.Expired) && CommittedAmount is null;
}
