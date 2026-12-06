using Microsoft.EntityFrameworkCore;
using TaxVision.Subscription.Application.Abstractions;
using TaxVision.Subscription.Domain.Metrics;

namespace TaxVision.Subscription.Infrastructure.Persistence.Repositories;

public sealed class MrrSnapshotRepository(SubscriptionDbContext db) : IMrrSnapshotRepository
{
    public Task<bool> ExistsAsync(DateTime monthStartUtc, CancellationToken ct = default) =>
        db.MrrMonthlySnapshots.AsNoTracking().AnyAsync(s => s.MonthStartUtc == monthStartUtc, ct);

    public async Task<IReadOnlyList<MrrMonthlySnapshot>> GetMonthAsync(
        DateTime monthStartUtc,
        CancellationToken ct = default
    ) =>
        await db
            .MrrMonthlySnapshots.AsNoTracking()
            .Include(s => s.Offices)
            .Where(s => s.MonthStartUtc == monthStartUtc)
            .ToListAsync(ct);

    public async Task AddAsync(MrrMonthlySnapshot snapshot, CancellationToken ct = default) =>
        await db.MrrMonthlySnapshots.AddAsync(snapshot, ct);
}
