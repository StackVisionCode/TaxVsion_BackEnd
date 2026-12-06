using TaxVision.Auth.Domain.Platform;

namespace TaxVision.Auth.Application.Abstractions;

/// <summary>Concesiones de emergencia (DV2-05), siempre de la oficina de plataforma. Sin borrado.</summary>
public interface IEmergencyAccessGrantRepository
{
    Task<EmergencyAccessGrant?> GetAsync(Guid id, CancellationToken ct);

    /// <summary>Solo lectura; las más recientes primero.</summary>
    Task<IReadOnlyList<EmergencyAccessGrant>> ListAsync(EmergencyAccessGrantStatus? status, CancellationToken ct);

    /// <summary>Activas y sin vencer por hora del usuario: suman sus permisos.</summary>
    Task<IReadOnlyList<EmergencyAccessGrant>> GetActiveForUserAsync(Guid userId, DateTime nowUtc, CancellationToken ct);

    /// <summary>La activa y sin vencer del usuario para esa oficina, o null (ABAC por oficina, V2-F3-L03).</summary>
    Task<EmergencyAccessGrant?> GetActiveGrantForAsync(
        Guid userId,
        Guid targetTenantId,
        DateTime nowUtc,
        CancellationToken ct
    );

    /// <summary>Hay una pedida o activa del mismo operador para esa oficina.</summary>
    Task<bool> HasOpenForAsync(Guid requesterUserId, Guid targetTenantId, CancellationToken ct);

    /// <summary>Ids que el job debe vencer: activas pasada su hora y solicitudes fuera de plazo.</summary>
    Task<IReadOnlyList<Guid>> GetDueAsync(DateTime nowUtc, int take, CancellationToken ct);

    Task AddAsync(EmergencyAccessGrant grant, CancellationToken ct);
}
