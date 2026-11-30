using BuildingBlocks.Messaging.SubscriptionIntegrationEvents;
using TaxVision.Subscription.Application.Usage;
using TaxVision.Subscription.Tests.TestDoubles;
using Xunit;

namespace TaxVision.Subscription.Tests.Application;

/// <summary>
/// Proyección del consumo que publica cada servicio dueño: una fila por oficina, clave y período; idempotente por
/// <c>Sequence</c> (una secuencia menor o igual se descarta: llegó tarde o repetida).
/// </summary>
public sealed class TenantUsageSummaryChangedConsumerTests
{
    private const string Key = "communication.max_monthly_minutes";
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly DateTime Start = new(2026, 11, 15, 5, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task The_first_summary_of_a_period_creates_its_row()
    {
        var repository = new FakeTenantUsageSummaryRepository();
        var unitOfWork = new FakeUnitOfWork();

        await HandleAsync(Event(sequence: 3, used: 40, reserved: 5), repository, unitOfWork);

        var row = Assert.Single(repository.Rows);
        Assert.Equal(Tenant, row.TenantId);
        Assert.Equal(Key, row.Key);
        Assert.Equal("2026-11-15", row.PeriodKey);
        Assert.Equal(40, row.Used);
        Assert.Equal(5, row.Reserved);
        Assert.Equal(3, row.Sequence);
        Assert.Equal(Start.AddMonths(1), row.PeriodEndUtc);
        Assert.Equal(1, unitOfWork.SaveChangesCallCount);
    }

    [Fact]
    public async Task A_higher_sequence_replaces_the_totals()
    {
        var repository = new FakeTenantUsageSummaryRepository();
        await HandleAsync(Event(sequence: 3, used: 40, reserved: 5), repository, new FakeUnitOfWork());

        await HandleAsync(Event(sequence: 4, used: 46, reserved: 0), repository, new FakeUnitOfWork());

        var row = Assert.Single(repository.Rows);
        Assert.Equal(46, row.Used);
        Assert.Equal(0, row.Reserved);
        Assert.Equal(4, row.Sequence);
    }

    [Theory]
    [InlineData(2L)]
    [InlineData(3L)]
    public async Task A_lower_or_repeated_sequence_is_discarded(long sequence)
    {
        var repository = new FakeTenantUsageSummaryRepository();
        await HandleAsync(Event(sequence: 3, used: 40, reserved: 5), repository, new FakeUnitOfWork());
        var unitOfWork = new FakeUnitOfWork();

        await HandleAsync(Event(sequence, used: 10, reserved: 0), repository, unitOfWork);

        var row = Assert.Single(repository.Rows);
        Assert.Equal(40, row.Used);
        Assert.Equal(3, row.Sequence);
        Assert.Equal(0, unitOfWork.SaveChangesCallCount);
    }

    [Fact]
    public async Task Each_period_keeps_its_own_row()
    {
        var repository = new FakeTenantUsageSummaryRepository();
        await HandleAsync(Event(sequence: 9, used: 300, reserved: 0), repository, new FakeUnitOfWork());

        await HandleAsync(
            Event(sequence: 1, used: 2, reserved: 0) with
            {
                PeriodKey = "2026-12-15",
                PeriodStartUtc = Start.AddMonths(1),
                PeriodEndUtc = Start.AddMonths(2),
            },
            repository,
            new FakeUnitOfWork()
        );

        Assert.Equal(2, repository.Rows.Count);
    }

    [Fact]
    public async Task A_malformed_summary_is_dropped_without_saving()
    {
        var repository = new FakeTenantUsageSummaryRepository();
        var unitOfWork = new FakeUnitOfWork();

        await HandleAsync(Event(sequence: 1, used: -1, reserved: 0), repository, unitOfWork);

        Assert.Empty(repository.Rows);
        Assert.Equal(0, unitOfWork.SaveChangesCallCount);
    }

    private static TenantUsageSummaryChangedIntegrationEvent Event(long sequence, long used, long reserved) =>
        new()
        {
            TenantId = Tenant,
            CorrelationId = "corr",
            Key = Key,
            PeriodKey = "2026-11-15",
            PeriodStartUtc = Start,
            PeriodEndUtc = Start.AddMonths(1),
            Used = used,
            Reserved = reserved,
            Sequence = sequence,
            MeasuredAtUtc = Start.AddDays(3),
        };

    private static Task HandleAsync(
        TenantUsageSummaryChangedIntegrationEvent evt,
        FakeTenantUsageSummaryRepository repository,
        FakeUnitOfWork unitOfWork
    ) =>
        TenantUsageSummaryChangedConsumer.Handle(
            evt,
            repository,
            unitOfWork,
            new FakeCorrelationContext(),
            CancellationToken.None
        );
}
