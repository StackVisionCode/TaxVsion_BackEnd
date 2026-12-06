using BuildingBlocks.Common;
using BuildingBlocks.Messaging.PlatformIntegrationEvents;

namespace TaxVision.Tasks.Application.Platform;

/// <summary>
/// Conteos de una oficina para la consola: tareas por categoría (la papelera aparte) y formularios por estado. Solo
/// números.
/// </summary>
public sealed record TasksTenantSummaryResponse(
    int Tasks,
    int TasksOpen,
    int TasksCompleted,
    int TasksCancelled,
    int TasksInTrash,
    int FormRequests,
    int FormRequestsPending,
    int FormRequestsSubmitted,
    int FormRequestsReturned,
    int FormRequestsCompleted,
    int FormRequestsCancelled
);

/// <summary>Un revelado de respuesta sensible como metadato: sobre qué formulario, quién, resultado y cuándo.</summary>
public sealed record FormRevealAuditEntryResponse(
    Guid? FormRequestId,
    Guid? ActorUserId,
    string Outcome,
    DateTime OccurredAtUtc
);

/// <summary>Lectura de plataforma (CQRS): la oficina sale de la ruta, nunca del token del operador.</summary>
public interface ITasksPlatformReadService
{
    Task<TasksTenantSummaryResponse> GetTenantSummaryAsync(Guid tenantId, CancellationToken ct);

    Task<PagedResult<FormRevealAuditEntryResponse>> ListRevealAuditAsync(
        Guid tenantId,
        int page,
        int size,
        CancellationToken ct
    );
}

public sealed record GetTasksTenantSummaryQuery(Guid TenantId);

public sealed record ListFormRevealAuditQuery(
    Guid TenantId,
    int Page,
    int Size,
    PlatformOperatorStamp? Operator = null
);
