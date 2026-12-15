using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Domain.OfficeExports;
using TaxVision.Auth.Domain.Users;

namespace TaxVision.Auth.Infrastructure.Persistence.Repositories;

// IgnoreQueryFilters(): son filas de la plataforma y las leen la oficina, la consola y el job.
public sealed class OfficeExportRepository(AuthDbContext db) : IOfficeExportRepository
{
    public Task<OfficeExportRequest?> GetAsync(Guid requestId, CancellationToken ct) =>
        Requests().FirstOrDefaultAsync(request => request.Id == requestId, ct);

    public Task<OfficeExportRequest?> GetLatestAsync(Guid officeTenantId, CancellationToken ct) =>
        Requests()
            .AsNoTracking()
            .Where(request => request.OfficeTenantId == officeTenantId)
            .OrderByDescending(request => request.RequestedAtUtc)
            .FirstOrDefaultAsync(ct);

    public Task<OfficeExportRequest?> GetPendingAsync(Guid officeTenantId, CancellationToken ct) =>
        Requests()
            .FirstOrDefaultAsync(
                request =>
                    request.OfficeTenantId == officeTenantId && request.Status == OfficeExportRequestStatus.Pending,
                ct
            );

    public async Task<IReadOnlyList<OfficeExportRequest>> ListAsync(
        OfficeExportRequestStatus? status,
        Guid? officeTenantId,
        int take,
        CancellationToken ct
    ) =>
        await Requests()
            .AsNoTracking()
            .Where(request => status == null || request.Status == status)
            .Where(request => officeTenantId == null || request.OfficeTenantId == officeTenantId)
            .OrderBy(request => request.Status == OfficeExportRequestStatus.Pending ? 0 : 1)
            .ThenByDescending(request => request.RequestedAtUtc)
            .Take(take)
            .ToListAsync(ct);

    public async Task<IReadOnlyList<Guid>> GetDueReminderIdsAsync(
        DateTime alertedBeforeUtc,
        int take,
        CancellationToken ct
    ) =>
        await Requests()
            .AsNoTracking()
            .Where(request =>
                request.Status == OfficeExportRequestStatus.Pending && request.LastAlertAtUtc <= alertedBeforeUtc
            )
            .OrderBy(request => request.LastAlertAtUtc)
            .Take(take)
            .Select(request => request.Id)
            .ToListAsync(ct);

    public async Task AddAsync(OfficeExportRequest request, CancellationToken ct) =>
        await db.OfficeExportRequests.AddAsync(request, ct);

    public Task<OfficeExportPolicy?> GetPolicyAsync(CancellationToken ct) =>
        db.OfficeExportPolicies.FirstOrDefaultAsync(policy => policy.Id == OfficeExportPolicy.GlobalId, ct);

    public async Task AddPolicyAsync(OfficeExportPolicy policy, CancellationToken ct) =>
        await db.OfficeExportPolicies.AddAsync(policy, ct);

    public async Task<IReadOnlyDictionary<Guid, User>> GetUsersAsync(
        IReadOnlyCollection<Guid> userIds,
        CancellationToken ct
    )
    {
        if (userIds.Count == 0)
            return new Dictionary<Guid, User>();
        var ids = userIds.Distinct().ToList();
        return await db
            .Users.IgnoreQueryFilters()
            .AsNoTracking()
            .Where(user => ids.Contains(user.Id))
            .ToDictionaryAsync(user => user.Id, ct);
    }

    private IQueryable<OfficeExportRequest> Requests() =>
        db.OfficeExportRequests.IgnoreQueryFilters().Where(request => request.TenantId == PlatformTenant.Id);
}
