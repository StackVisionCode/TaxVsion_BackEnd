using Microsoft.EntityFrameworkCore;
using TaxVision.Subscription.Application.Admin.Idempotency;
using TaxVision.Subscription.Domain.Admin;

namespace TaxVision.Subscription.Infrastructure.Persistence.Repositories;

public sealed class AdminIdempotencyKeyRepository(SubscriptionDbContext db) : IAdminIdempotencyKeyRepository
{
    public Task<AdminIdempotencyKey?> FindAsync(
        Guid operatorUserId,
        string route,
        string key,
        CancellationToken ct = default
    ) =>
        db.AdminIdempotencyKeys.FirstOrDefaultAsync(
            k => k.OperatorUserId == operatorUserId && k.Route == route && k.Key == key,
            ct
        );

    public async Task AddAsync(AdminIdempotencyKey entry, CancellationToken ct = default) =>
        await db.AdminIdempotencyKeys.AddAsync(entry, ct);

    public void Remove(AdminIdempotencyKey entry) => db.AdminIdempotencyKeys.Remove(entry);
}
