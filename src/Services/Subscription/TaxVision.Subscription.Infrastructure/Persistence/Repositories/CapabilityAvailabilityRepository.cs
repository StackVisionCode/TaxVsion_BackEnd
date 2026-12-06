using Microsoft.EntityFrameworkCore;
using TaxVision.Subscription.Application.Abstractions;
using TaxVision.Subscription.Domain.Catalog;

namespace TaxVision.Subscription.Infrastructure.Persistence.Repositories;

public sealed class CapabilityAvailabilityRepository(SubscriptionDbContext db) : ICapabilityAvailabilityRepository
{
    public Task<CapabilityAvailability?> GetByKeyForUpdateAsync(string key, CancellationToken ct = default) =>
        db.CapabilityAvailabilities.FirstOrDefaultAsync(capability => capability.Key == key, ct);

    public async Task<IReadOnlyList<CapabilityAvailability>> ListAsync(CancellationToken ct = default) =>
        await db.CapabilityAvailabilities.AsNoTracking().OrderBy(capability => capability.Key).ToListAsync(ct);

    public async Task<IReadOnlySet<string>> GetPausedKeysAsync(CancellationToken ct = default)
    {
        var keys = await db
            .CapabilityAvailabilities.AsNoTracking()
            .Where(capability => capability.Status == CapabilityStatus.ComingSoon)
            .Select(capability => capability.Key)
            .ToListAsync(ct);
        return keys.ToHashSet(StringComparer.Ordinal);
    }

    public async Task AddAsync(CapabilityAvailability capability, CancellationToken ct = default) =>
        await db.CapabilityAvailabilities.AddAsync(capability, ct);
}
