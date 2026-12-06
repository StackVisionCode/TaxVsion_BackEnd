using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Domain.Platform;

namespace TaxVision.Auth.Infrastructure.Persistence.Repositories;

// Siempre la oficina de plataforma, de forma explícita: no depende del tenant del contexto. Sin borrado.
public sealed class SecurityIncidentRepository(AuthDbContext db) : ISecurityIncidentRepository
{
    public Task<SecurityIncident?> GetAsync(Guid id, CancellationToken ct) =>
        Incidents()
            .Include(incident => incident.Offices)
            .Include(incident => incident.Notices)
            .AsSplitQuery()
            .FirstOrDefaultAsync(incident => incident.Id == id, ct);

    public async Task<IReadOnlyList<SecurityIncident>> ListAsync(
        SecurityIncidentStatus? status,
        CancellationToken ct
    ) =>
        await Incidents()
            .AsNoTracking()
            .Include(incident => incident.Offices)
            .Where(incident => status == null || incident.Status == status)
            .OrderByDescending(incident => incident.DiscoveredAtUtc)
            .AsSplitQuery()
            .ToListAsync(ct);

    public Task<bool> HasOpenIncidentForOfficeAsync(Guid officeTenantId, CancellationToken ct) =>
        Incidents()
            .AnyAsync(
                incident =>
                    incident.Status != SecurityIncidentStatus.Closed
                    && incident.Offices.Any(office => office.OfficeTenantId == officeTenantId),
                ct
            );

    public async Task AddAsync(SecurityIncident incident, CancellationToken ct) =>
        await db.SecurityIncidents.AddAsync(incident, ct);

    private IQueryable<SecurityIncident> Incidents() =>
        db.SecurityIncidents.IgnoreQueryFilters().Where(incident => incident.TenantId == PlatformTenant.Id);
}
