using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Domain.Platform;

namespace TaxVision.Auth.Infrastructure.Persistence.Repositories;

// Siempre la oficina de plataforma, de forma explícita: se lee también al emitir y al resolver permisos. Sin borrado.
public sealed class EmergencyAccessGrantRepository(AuthDbContext db) : IEmergencyAccessGrantRepository
{
    public Task<EmergencyAccessGrant?> GetAsync(Guid id, CancellationToken ct) =>
        Grants().FirstOrDefaultAsync(grant => grant.Id == id, ct);

    public async Task<IReadOnlyList<EmergencyAccessGrant>> ListAsync(
        EmergencyAccessGrantStatus? status,
        CancellationToken ct
    ) =>
        await Grants()
            .AsNoTracking()
            .Where(grant => status == null || grant.Status == status)
            .OrderByDescending(grant => grant.RequestedAtUtc)
            .ToListAsync(ct);

    public async Task<IReadOnlyList<EmergencyAccessGrant>> GetActiveForUserAsync(
        Guid userId,
        DateTime nowUtc,
        CancellationToken ct
    ) =>
        await Grants()
            .AsNoTracking()
            .Where(grant =>
                grant.RequesterUserId == userId
                && grant.Status == EmergencyAccessGrantStatus.Active
                && grant.ExpiresAtUtc > nowUtc
            )
            .ToListAsync(ct);

    public Task<EmergencyAccessGrant?> GetActiveGrantForAsync(
        Guid userId,
        Guid targetTenantId,
        DateTime nowUtc,
        CancellationToken ct
    ) =>
        Grants()
            .AsNoTracking()
            .FirstOrDefaultAsync(
                grant =>
                    grant.RequesterUserId == userId
                    && grant.TargetTenantId == targetTenantId
                    && grant.Status == EmergencyAccessGrantStatus.Active
                    && grant.ExpiresAtUtc > nowUtc,
                ct
            );

    public Task<bool> HasOpenForAsync(Guid requesterUserId, Guid targetTenantId, CancellationToken ct) =>
        Grants()
            .AnyAsync(
                grant =>
                    grant.RequesterUserId == requesterUserId
                    && grant.TargetTenantId == targetTenantId
                    && (
                        grant.Status == EmergencyAccessGrantStatus.Requested
                        || grant.Status == EmergencyAccessGrantStatus.Active
                    ),
                ct
            );

    public async Task<IReadOnlyList<Guid>> GetDueAsync(DateTime nowUtc, int take, CancellationToken ct) =>
        await Grants()
            .AsNoTracking()
            .Where(grant =>
                (grant.Status == EmergencyAccessGrantStatus.Active && grant.ExpiresAtUtc <= nowUtc)
                || (grant.Status == EmergencyAccessGrantStatus.Requested && grant.ApprovalDeadlineUtc <= nowUtc)
            )
            .OrderBy(grant => grant.RequestedAtUtc)
            .Take(take)
            .Select(grant => grant.Id)
            .ToListAsync(ct);

    public async Task AddAsync(EmergencyAccessGrant grant, CancellationToken ct) =>
        await db.EmergencyAccessGrants.AddAsync(grant, ct);

    private IQueryable<EmergencyAccessGrant> Grants() =>
        db.EmergencyAccessGrants.IgnoreQueryFilters().Where(grant => grant.TenantId == PlatformTenant.Id);
}
