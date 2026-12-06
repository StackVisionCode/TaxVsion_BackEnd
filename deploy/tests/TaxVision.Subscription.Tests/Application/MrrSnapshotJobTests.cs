using TaxVision.Subscription.Application.Abstractions;
using TaxVision.Subscription.Application.Admin.Queries;
using TaxVision.Subscription.Application.Metrics;
using TaxVision.Subscription.Domain.Metrics;
using TaxVision.Subscription.Domain.Subscriptions;
using TaxVision.Subscription.Domain.ValueObjects;

namespace TaxVision.Subscription.Tests.Application;

/// <summary>
/// V2-F6-L09: el job guarda una foto por mes cerrado con el MRR por oficina y los movimientos (nuevo, expansión,
/// contracción, baja) contra el mes anterior. Una unidad por mes; correr dos veces no duplica.
/// </summary>
public sealed class MrrSnapshotJobTests
{
    private static readonly DateTime November = new(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime Now = new(2026, 12, 4, 3, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task Is_idempotent_per_month()
    {
        var store = new InMemoryMrrSnapshots();
        var reader = new FixedOffices(Office(Guid.NewGuid(), 10_000));

        var first = await MrrSnapshotStep.TakeAsync(November, reader, store, Now, CancellationToken.None);
        var second = await MrrSnapshotStep.TakeAsync(November, reader, store, Now, CancellationToken.None);

        Assert.True(first);
        Assert.False(second);
        var snapshot = Assert.Single(store.Saved);
        Assert.Equal(
            (November, "USD", 10_000L, 1),
            (snapshot.MonthStartUtc, snapshot.Currency, snapshot.MrrCents, snapshot.PayingOffices)
        );
    }

    [Fact]
    public async Task Classifies_movements_against_the_previous_month()
    {
        var (kept, grew, shrank, left, joined) = (
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid()
        );
        var store = new InMemoryMrrSnapshots();
        store.Saved.Add(
            MrrMonthlySnapshot
                .Take(
                    November.AddMonths(-1),
                    "USD",
                    new Dictionary<Guid, long>
                    {
                        [kept] = 5_000,
                        [grew] = 10_000,
                        [shrank] = 10_000,
                        [left] = 4_000,
                    },
                    null,
                    Now.AddMonths(-1)
                )
                .Value
        );
        var reader = new FixedOffices(
            Office(kept, 5_000),
            Office(grew, 15_000),
            Office(shrank, 7_000),
            Office(joined, 2_000)
        );

        await MrrSnapshotStep.TakeAsync(November, reader, store, Now, CancellationToken.None);

        var snapshot = store.Saved.Single(s => s.MonthStartUtc == November);
        Assert.Equal(
            (29_000L, 2_000L, 5_000L, 3_000L, 4_000L),
            (
                snapshot.MrrCents,
                snapshot.NewCents,
                snapshot.ExpansionCents,
                snapshot.ContractionCents,
                snapshot.ChurnCents
            )
        );
        // MRR de este mes = anterior + nuevo + expansión − contracción − baja.
        var previous = store.Saved.Single(s => s.MonthStartUtc == November.AddMonths(-1));
        Assert.Equal(
            snapshot.MrrCents,
            previous.MrrCents
                + snapshot.NewCents
                + snapshot.ExpansionCents
                - snapshot.ContractionCents
                - snapshot.ChurnCents
        );
    }

    private static MrrOffice Office(Guid tenantId, long baseCents) =>
        new(
            tenantId,
            "enterprise",
            SubscriptionStatus.Active,
            false,
            false,
            BillingCycle.Monthly,
            baseCents,
            "USD",
            [],
            null
        );

    private sealed class FixedOffices(params MrrOffice[] offices) : ICommercialMetricsReader
    {
        public Task<IReadOnlyList<SubscriptionMetricRow>> ListSubscriptionsAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<SubscriptionMetricRow>>([]);

        public Task<IReadOnlyList<MrrOffice>> ListMrrOfficesAsync(DateTime nowUtc, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<MrrOffice>>(offices);
    }

    private sealed class InMemoryMrrSnapshots : IMrrSnapshotRepository
    {
        public List<MrrMonthlySnapshot> Saved { get; } = [];

        public Task<bool> ExistsAsync(DateTime monthStartUtc, CancellationToken ct = default) =>
            Task.FromResult(Saved.Any(s => s.MonthStartUtc == monthStartUtc));

        public Task<IReadOnlyList<MrrMonthlySnapshot>> GetMonthAsync(
            DateTime monthStartUtc,
            CancellationToken ct = default
        ) =>
            Task.FromResult<IReadOnlyList<MrrMonthlySnapshot>>(
                Saved.Where(s => s.MonthStartUtc == monthStartUtc).ToList()
            );

        public Task AddAsync(MrrMonthlySnapshot snapshot, CancellationToken ct = default)
        {
            Saved.Add(snapshot);
            return Task.CompletedTask;
        }
    }
}
