using TaxVision.Auth.Domain.OfficeExports;
using TaxVision.Auth.Domain.Users;

namespace TaxVision.Auth.Application.Abstractions;

/// <summary>
/// Pedidos de exportación de las oficinas (filas de la plataforma) y sus plazos. Las consultas comparan la oficina de
/// forma explícita: se usan desde la oficina, la consola, los consumers y el job.
/// </summary>
public interface IOfficeExportRepository
{
    Task<OfficeExportRequest?> GetAsync(Guid requestId, CancellationToken ct);

    /// <summary>El último pedido de la oficina, en cualquier estado.</summary>
    Task<OfficeExportRequest?> GetLatestAsync(Guid officeTenantId, CancellationToken ct);

    Task<OfficeExportRequest?> GetPendingAsync(Guid officeTenantId, CancellationToken ct);

    /// <summary>Solo lectura; los pendientes primero y después los más recientes.</summary>
    Task<IReadOnlyList<OfficeExportRequest>> ListAsync(
        OfficeExportRequestStatus? status,
        Guid? officeTenantId,
        int take,
        CancellationToken ct
    );

    /// <summary>Pendientes cuyo último aviso a los operadores es de <paramref name="alertedBeforeUtc"/> o antes.</summary>
    Task<IReadOnlyList<Guid>> GetDueReminderIdsAsync(DateTime alertedBeforeUtc, int take, CancellationToken ct);

    Task AddAsync(OfficeExportRequest request, CancellationToken ct);

    Task<OfficeExportPolicy?> GetPolicyAsync(CancellationToken ct);

    Task AddPolicyAsync(OfficeExportPolicy policy, CancellationToken ct);

    /// <summary>Usuarios por id para mostrar sus datos; solo lectura.</summary>
    Task<IReadOnlyDictionary<Guid, User>> GetUsersAsync(IReadOnlyCollection<Guid> userIds, CancellationToken ct);
}
