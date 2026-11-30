using BuildingBlocks.Results;

namespace BuildingBlocks.Quotas;

/// <summary>
/// Libro de cuota del servicio dueño de una clave: reservar, confirmar y liberar unidades de forma atómica (UPDATE
/// condicional) e idempotente por <c>OperationId</c>. Va en la base del servicio y en la transacción de la operación
/// de negocio cuando la hay. Nunca llama a otro servicio.
/// </summary>
public interface IQuotaLedger
{
    /// <summary>Reserva solo si cabe. Misma operación y cantidad → AlreadyReserved; otra cantidad → error.</summary>
    Task<Result<QuotaReservationOutcome>> TryReserveAsync(
        QuotaReservationRequest request,
        CancellationToken ct = default
    );

    /// <summary>Pasa la cantidad real (≤ reservada; por defecto, la reservada) a Used. Repetir no cambia nada.</summary>
    Task<Result<QuotaUsage>> CommitAsync(
        Guid tenantId,
        string key,
        string operationId,
        long? actualAmount = null,
        CancellationToken ct = default
    );

    /// <summary>Devuelve una reserva sin confirmar (fallo técnico, cancelación previa). Repetir no cambia nada.</summary>
    Task<Result<QuotaUsage>> ReleaseAsync(
        Guid tenantId,
        string key,
        string operationId,
        CancellationToken ct = default
    );

    /// <summary>Capacidad y concurrencia: la unidad confirmada deja de existir (buzón desconectado, llamada cerrada).</summary>
    Task<Result<QuotaUsage>> ReleaseUnitAsync(
        Guid tenantId,
        string key,
        string operationId,
        CancellationToken ct = default
    );

    /// <summary>Libera las reservas vencidas sin confirmar; cada una en su transacción. Devuelve cuántas.</summary>
    Task<int> ExpireAsync(DateTime nowUtc, int batchSize = 100, CancellationToken ct = default);

    /// <summary>Lectura por clave primaria; ceros si el período no tiene fila.</summary>
    Task<QuotaUsage> GetUsageAsync(Guid tenantId, string key, string periodKey, CancellationToken ct = default);
}
