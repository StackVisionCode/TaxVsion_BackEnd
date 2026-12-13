using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Domain.Ownership;
using TaxVision.Auth.Domain.Users;

namespace TaxVision.Auth.Infrastructure.Persistence.Repositories;

// IgnoreQueryFilters() con el tenant comparado explícito: lo llaman la oficina, la consola y el job.
public sealed class OwnershipRepository(AuthDbContext db) : IOwnershipRepository
{
    public Task<OwnershipTransfer?> GetTransferAsync(Guid tenantId, Guid transferId, CancellationToken ct) =>
        Transfers().FirstOrDefaultAsync(transfer => transfer.Id == transferId && transfer.TenantId == tenantId, ct);

    public Task<OwnershipTransfer?> GetOpenTransferAsync(Guid tenantId, DateTime nowUtc, CancellationToken ct) =>
        Transfers()
            .Where(transfer =>
                transfer.TenantId == tenantId
                && (
                    (transfer.Status == OwnershipTransferStatus.Pending && transfer.ExpiresAtUtc > nowUtc)
                    || (transfer.Status == OwnershipTransferStatus.Accepted && transfer.RevertibleUntilUtc > nowUtc)
                )
            )
            .OrderByDescending(transfer => transfer.CreatedAtUtc)
            .FirstOrDefaultAsync(ct);

    public Task<OwnershipTransfer?> GetPendingTransferAsync(Guid tenantId, CancellationToken ct) =>
        Transfers()
            .FirstOrDefaultAsync(
                transfer => transfer.TenantId == tenantId && transfer.Status == OwnershipTransferStatus.Pending,
                ct
            );

    public async Task<IReadOnlyList<Guid>> GetDueTransferIdsAsync(DateTime nowUtc, int take, CancellationToken ct) =>
        await Transfers()
            .AsNoTracking()
            .Where(transfer => transfer.Status == OwnershipTransferStatus.Pending && transfer.ExpiresAtUtc <= nowUtc)
            .OrderBy(transfer => transfer.ExpiresAtUtc)
            .Take(take)
            .Select(transfer => transfer.Id)
            .ToListAsync(ct);

    public Task<OwnershipTransfer?> GetTransferByIdAsync(Guid transferId, CancellationToken ct) =>
        Transfers().FirstOrDefaultAsync(transfer => transfer.Id == transferId, ct);

    public async Task AddTransferAsync(OwnershipTransfer transfer, CancellationToken ct) =>
        await db.OwnershipTransfers.AddAsync(transfer, ct);

    public Task<IdentitySupportRequest?> GetRequestAsync(Guid requestId, CancellationToken ct) =>
        Requests().FirstOrDefaultAsync(request => request.Id == requestId, ct);

    public async Task<IReadOnlyList<IdentitySupportRequest>> ListRequestsAsync(
        IdentitySupportRequestStatus? status,
        Guid? targetTenantId,
        Guid? userId,
        int take,
        CancellationToken ct
    ) =>
        await Requests()
            .AsNoTracking()
            .Where(request => status == null || request.Status == status)
            .Where(request => targetTenantId == null || request.TargetTenantId == targetTenantId)
            .Where(request => userId == null || request.TargetUserId == userId || request.NewOwnerUserId == userId)
            .OrderByDescending(request => request.RequestedAtUtc)
            .Take(take)
            .ToListAsync(ct);

    public Task<bool> HasPendingRequestAsync(
        IdentitySupportRequestKind kind,
        Guid targetUserId,
        CancellationToken ct
    ) =>
        Requests()
            .AnyAsync(
                request =>
                    request.Kind == kind
                    && request.TargetUserId == targetUserId
                    && request.Status == IdentitySupportRequestStatus.Pending,
                ct
            );

    public Task<IdentitySupportRequest?> GetPendingOwnerChangeAsync(Guid tenantId, CancellationToken ct) =>
        Requests()
            .Where(request =>
                request.TargetTenantId == tenantId
                && request.Kind == IdentitySupportRequestKind.OwnerChange
                && request.Status == IdentitySupportRequestStatus.Pending
            )
            .OrderByDescending(request => request.RequestedAtUtc)
            .FirstOrDefaultAsync(ct);

    public async Task AddRequestAsync(IdentitySupportRequest request, CancellationToken ct) =>
        await db.IdentitySupportRequests.AddAsync(request, ct);

    public Task<IdentitySupportPolicy?> GetPolicyAsync(CancellationToken ct) =>
        db.IdentitySupportPolicies.FirstOrDefaultAsync(policy => policy.Id == IdentitySupportPolicy.GlobalId, ct);

    public async Task AddPolicyAsync(IdentitySupportPolicy policy, CancellationToken ct) =>
        await db.IdentitySupportPolicies.AddAsync(policy, ct);

    public Task<User?> GetOwnerAsync(Guid tenantId, CancellationToken ct) =>
        db
            .Users.IgnoreQueryFilters()
            .FirstOrDefaultAsync(
                user =>
                    user.TenantId == tenantId
                    && user.IsActive
                    && user.ActorType == UserActorType.TenantAdmin
                    && user.SlotPriorityAt == DateTime.MinValue,
                ct
            );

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

    private IQueryable<OwnershipTransfer> Transfers() => db.OwnershipTransfers.IgnoreQueryFilters();

    private IQueryable<IdentitySupportRequest> Requests() =>
        db.IdentitySupportRequests.IgnoreQueryFilters().Where(request => request.TenantId == PlatformTenant.Id);
}
