using BuildingBlocks.Common;
using TaxVision.Auth.Domain.Platform;

namespace TaxVision.Auth.Application.Abstractions;

/// <summary>Filtros de la auditoría de operadores; las fechas aplican sobre <c>OccurredAtUtc</c>.</summary>
/// <param name="ExcludedActions">Deja fuera estas acciones y todo lo del mismo recurso.</param>
public sealed record PlatformAuditFilter(
    Guid? OperatorUserId,
    Guid? TargetTenantId,
    string? Action,
    DateTime? FromUtc,
    DateTime? ToUtc,
    string? Outcome = null,
    IReadOnlyCollection<string>? ExcludedActions = null
);

/// <summary>Lectura de la auditoría de operadores (V2-F2-L03). Más reciente primero.</summary>
public interface IPlatformAuditReader
{
    Task<PagedResult<PlatformAuditEntry>> ListAsync(
        PlatformAuditFilter filter,
        int page,
        int size,
        CancellationToken ct
    );

    Task<IReadOnlyList<PlatformAuditEntry>> ExportAsync(PlatformAuditFilter filter, int take, CancellationToken ct);
}
