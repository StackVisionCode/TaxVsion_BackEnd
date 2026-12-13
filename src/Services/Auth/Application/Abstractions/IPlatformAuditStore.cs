using TaxVision.Auth.Domain.Platform;

namespace TaxVision.Auth.Application.Abstractions;

/// <summary>Almacén de solo escritura de la auditoría de operadores: no hay métodos para cambiar ni borrar.</summary>
public interface IPlatformAuditStore
{
    Task<bool> ExistsAsync(Guid eventId, CancellationToken ct);

    /// <summary>F1-10 (PC-03): si el mismo operador ya hizo esa acción sobre la oficina desde la fecha dada.</summary>
    Task<bool> HasSimilarSinceAsync(
        Guid targetTenantId,
        Guid operatorUserId,
        string action,
        DateTime sinceUtc,
        CancellationToken ct
    );

    void Add(PlatformAuditEntry entry);

    /// <summary>Suelta una fila aún no guardada (choque con el índice único).</summary>
    void Discard(PlatformAuditEntry entry);
}
