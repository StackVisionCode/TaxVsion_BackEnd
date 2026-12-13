using TaxVision.Auth.Domain.Ownership;
using TaxVision.Auth.Domain.Users;

namespace TaxVision.Auth.Application.Abstractions;

/// <summary>
/// Transferencias de dueño (de cada oficina), pedidos de soporte de identidad (de la plataforma) y sus plazos. Las
/// consultas comparan el tenant de forma explícita: se usan desde la oficina, desde la consola y desde el job.
/// </summary>
public interface IOwnershipRepository
{
    Task<OwnershipTransfer?> GetTransferAsync(Guid tenantId, Guid transferId, CancellationToken ct);

    /// <summary>Pendiente sin caducar o aceptada con el plazo de revertir abierto; la más reciente.</summary>
    Task<OwnershipTransfer?> GetOpenTransferAsync(Guid tenantId, DateTime nowUtc, CancellationToken ct);

    /// <summary>La pendiente de la oficina, caducada o no (una sola por el índice único).</summary>
    Task<OwnershipTransfer?> GetPendingTransferAsync(Guid tenantId, CancellationToken ct);

    /// <summary>Ids de las pendientes ya caducadas, de todas las oficinas.</summary>
    Task<IReadOnlyList<Guid>> GetDueTransferIdsAsync(DateTime nowUtc, int take, CancellationToken ct);

    /// <summary>Para el job: sin tenant en contexto.</summary>
    Task<OwnershipTransfer?> GetTransferByIdAsync(Guid transferId, CancellationToken ct);

    Task AddTransferAsync(OwnershipTransfer transfer, CancellationToken ct);

    Task<IdentitySupportRequest?> GetRequestAsync(Guid requestId, CancellationToken ct);

    /// <summary>Solo lectura; los más recientes primero.</summary>
    Task<IReadOnlyList<IdentitySupportRequest>> ListRequestsAsync(
        IdentitySupportRequestStatus? status,
        Guid? targetTenantId,
        Guid? userId,
        int take,
        CancellationToken ct
    );

    Task<bool> HasPendingRequestAsync(IdentitySupportRequestKind kind, Guid targetUserId, CancellationToken ct);

    /// <summary>El cambio de dueño por soporte pendiente de la oficina, si hay.</summary>
    Task<IdentitySupportRequest?> GetPendingOwnerChangeAsync(Guid tenantId, CancellationToken ct);

    Task AddRequestAsync(IdentitySupportRequest request, CancellationToken ct);

    Task<IdentitySupportPolicy?> GetPolicyAsync(CancellationToken ct);

    Task AddPolicyAsync(IdentitySupportPolicy policy, CancellationToken ct);

    /// <summary>El dueño activo de la oficina (administrador en el primer asiento).</summary>
    Task<User?> GetOwnerAsync(Guid tenantId, CancellationToken ct);

    /// <summary>Usuarios por id para mostrar nombres; solo lectura.</summary>
    Task<IReadOnlyDictionary<Guid, User>> GetUsersAsync(IReadOnlyCollection<Guid> userIds, CancellationToken ct);
}
