using Microsoft.EntityFrameworkCore;
using TaxVision.Subscription.Application.Abstractions;
using TaxVision.Subscription.Domain.Migrations;

namespace TaxVision.Subscription.Infrastructure.Persistence.Repositories;

public sealed class PriceMigrationRepository(SubscriptionDbContext db) : IPriceMigrationRepository
{
    public async Task AddAsync(PriceMigration migration, CancellationToken ct = default) =>
        await db.PriceMigrations.AddAsync(migration, ct);

    public Task<PriceMigration?> GetAsync(Guid migrationId, CancellationToken ct = default) =>
        db
            .PriceMigrations.AsNoTracking()
            .Include(migration => migration.Offices)
            .FirstOrDefaultAsync(migration => migration.Id == migrationId, ct);

    public Task<PriceMigration?> GetForUpdateAsync(Guid migrationId, CancellationToken ct = default) =>
        db
            .PriceMigrations.Include(migration => migration.Offices)
            .FirstOrDefaultAsync(migration => migration.Id == migrationId, ct);

    public async Task<IReadOnlyList<PriceMigration>> ListWithWorkAsync(CancellationToken ct = default) =>
        await db
            .PriceMigrations.AsNoTracking()
            .Include(migration => migration.Offices)
            .Where(migration =>
                (
                    migration.Status == SubscriberMigrationStatus.Running
                    && migration.Offices.Any(office => office.Outcome == SubscriberMigrationOutcome.Pending)
                )
                || (
                    migration.Status == SubscriberMigrationStatus.Cancelled
                    && migration.Offices.Any(office => office.Outcome == SubscriberMigrationOutcome.Scheduled)
                )
            )
            .OrderBy(migration => migration.CreatedAtUtc)
            .ToListAsync(ct);
}
