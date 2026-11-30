using TaxVision.Subscription.Application.Abstractions;
using TaxVision.Subscription.Domain.AddOns;
using TaxVision.Subscription.Domain.Migrations;
using TaxVision.Subscription.Domain.Seats;

namespace TaxVision.Subscription.Tests.TestDoubles;

/// <summary>Add-ons y asientos de varias oficinas, como los lee el admin de plataforma.</summary>
public sealed class FakePriceHoldingsAcrossTenants : IPriceHoldingsAcrossTenants
{
    public List<TenantAddOn> AddOns { get; } = [];
    public List<SubscriptionSeat> Seats { get; } = [];

    public Task<IReadOnlyList<TenantAddOn>> ListLiveAddOnsAsync(
        Guid addOnDefinitionId,
        CancellationToken ct = default
    ) =>
        Task.FromResult<IReadOnlyList<TenantAddOn>>(
            AddOns.Where(addOn => addOn.AddOnDefinitionId == addOnDefinitionId).ToList()
        );

    public Task<IReadOnlyList<SubscriptionSeat>> ListLiveSeatsAsync(
        SeatType seatType,
        CancellationToken ct = default
    ) => Task.FromResult<IReadOnlyList<SubscriptionSeat>>(Seats.Where(seat => seat.Type == seatType).ToList());
}

public sealed class InMemoryPriceMigrationRepo : IPriceMigrationRepository
{
    public List<PriceMigration> Migrations { get; } = [];

    public Task AddAsync(PriceMigration migration, CancellationToken ct = default)
    {
        Migrations.Add(migration);
        return Task.CompletedTask;
    }

    public Task<PriceMigration?> GetAsync(Guid migrationId, CancellationToken ct = default) =>
        Task.FromResult(Migrations.FirstOrDefault(migration => migration.Id == migrationId));

    public Task<PriceMigration?> GetForUpdateAsync(Guid migrationId, CancellationToken ct = default) =>
        GetAsync(migrationId, ct);

    public Task<IReadOnlyList<PriceMigration>> ListWithWorkAsync(CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<PriceMigration>>(
            Migrations.Where(m => m.PendingTenantIds().Count > 0 || m.ScheduledTenantIds().Count > 0).ToList()
        );
}
