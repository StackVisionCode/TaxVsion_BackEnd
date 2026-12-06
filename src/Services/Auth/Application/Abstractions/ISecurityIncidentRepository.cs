using TaxVision.Auth.Domain.Platform;

namespace TaxVision.Auth.Application.Abstractions;

/// <summary>
/// Registro de incidentes de seguridad (DV2-22), siempre de la oficina de plataforma. Sin borrado: el registro se
/// conserva como la auditoría.
/// </summary>
public interface ISecurityIncidentRepository
{
    /// <summary>El incidente con sus oficinas y avisos, listo para cambiar.</summary>
    Task<SecurityIncident?> GetAsync(Guid id, CancellationToken ct);

    /// <summary>Solo lectura, con sus oficinas; los más recientes primero.</summary>
    Task<IReadOnlyList<SecurityIncident>> ListAsync(SecurityIncidentStatus? status, CancellationToken ct);

    /// <summary>Hay un incidente sin cerrar con esta oficina en su alcance (V2-F3-L02).</summary>
    Task<bool> HasOpenIncidentForOfficeAsync(Guid officeTenantId, CancellationToken ct);

    Task AddAsync(SecurityIncident incident, CancellationToken ct);
}
