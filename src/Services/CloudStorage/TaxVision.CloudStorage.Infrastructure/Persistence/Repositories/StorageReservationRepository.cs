using Microsoft.EntityFrameworkCore;
using TaxVision.CloudStorage.Application.Quotas;
using TaxVision.CloudStorage.Domain.Quotas;

namespace TaxVision.CloudStorage.Infrastructure.Persistence.Repositories;

public sealed class StorageReservationRepository(CloudStorageDbContext db) : IStorageReservationRepository
{
    public void Add(StorageReservation reservation) => db.StorageReservations.Add(reservation);

    public Task<StorageReservation?> GetAsync(Guid tenantId, Guid id, CancellationToken ct) =>
        db.StorageReservations.IgnoreQueryFilters().SingleOrDefaultAsync(r => r.TenantId == tenantId && r.Id == id, ct);

    public async Task<long> SumReservedAsync(Guid tenantId, CancellationToken ct) =>
        await db
            .StorageReservations.IgnoreQueryFilters()
            .Where(r => r.TenantId == tenantId && r.IsActive)
            .SumAsync(r => r.EstimatedBytes - r.ConsumedBytes, ct)
        + await db.HeldFiles.IgnoreQueryFilters().Where(h => h.TenantId == tenantId).SumAsync(h => h.ReservedBytes, ct);

    public async Task<IReadOnlyList<StorageReservationRef>> ListExpiredAsync(
        DateTime nowUtc,
        int take,
        CancellationToken ct
    ) =>
        await db
            .StorageReservations.IgnoreQueryFilters()
            .AsNoTracking()
            .Where(r => r.IsActive && r.ExpiresAtUtc <= nowUtc)
            .OrderBy(r => r.ExpiresAtUtc)
            .Take(take)
            .Select(r => new StorageReservationRef(r.TenantId, r.Id))
            .ToListAsync(ct);
}
