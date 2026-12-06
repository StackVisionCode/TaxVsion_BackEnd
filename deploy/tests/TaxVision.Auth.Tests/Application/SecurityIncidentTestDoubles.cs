using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Domain.Platform;

namespace TaxVision.Auth.Tests.Application;

/// <summary>Registro de incidentes en memoria; como el de SQL, no tiene borrado.</summary>
internal sealed class InMemorySecurityIncidentRepository : ISecurityIncidentRepository
{
    public List<SecurityIncident> Incidents { get; } = [];

    public Task<SecurityIncident?> GetAsync(Guid id, CancellationToken ct) =>
        Task.FromResult(Incidents.FirstOrDefault(incident => incident.Id == id));

    public Task<IReadOnlyList<SecurityIncident>> ListAsync(SecurityIncidentStatus? status, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<SecurityIncident>>(
            Incidents.Where(incident => status is null || incident.Status == status).ToList()
        );

    public Task<bool> HasOpenIncidentForOfficeAsync(Guid officeTenantId, CancellationToken ct) =>
        Task.FromResult(Incidents.Any(incident => incident.IsOpenForOffice(officeTenantId)));

    public Task AddAsync(SecurityIncident incident, CancellationToken ct)
    {
        Incidents.Add(incident);
        return Task.CompletedTask;
    }
}
