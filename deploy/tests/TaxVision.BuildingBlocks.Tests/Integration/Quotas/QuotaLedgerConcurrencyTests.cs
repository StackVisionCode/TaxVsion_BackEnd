using BuildingBlocks.Quotas;
using Xunit;

namespace TaxVision.BuildingBlocks.Tests.Integration.Quotas;

/// <summary>
/// La invariante «no superar el límite» la da el UPDATE condicional del motor, no una lectura previa: dos reservas
/// por la última unidad nunca pasan las dos; la fila del período se crea una sola vez; una operación repetida en
/// paralelo reserva una vez; caducar y confirmar a la vez no cuentan dos veces.
/// </summary>
public sealed class QuotaLedgerConcurrencyTests : IAsyncLifetime
{
    private const string Key = "signature.requests_per_period";
    private const string Period = "2026-11-15";

    private readonly QuotaLedgerDatabase _database = new(BuildingBlocksTestDatabase.NewSchema("quotacc"));

    public Task InitializeAsync() => _database.CreateAsync();

    public Task DisposeAsync() => _database.DropAsync();

    [Fact]
    public async Task Two_simultaneous_reservations_for_the_last_unit_never_both_pass()
    {
        for (var round = 0; round < 15; round++)
        {
            var tenant = Guid.NewGuid();
            var outcomes = await Task.WhenAll(
                Enumerable.Range(0, 2).Select(i => ReserveInOwnContextAsync(tenant, $"op-{i}", limit: 1))
            );

            Assert.Single(outcomes, o => o.Decision == QuotaReserveDecision.Reserved);
            Assert.Single(outcomes, o => o.Decision == QuotaReserveDecision.Exceeded);
            Assert.Equal(1, (await UsageAsync(tenant)).Reserved);
        }
    }

    [Fact]
    public async Task The_second_reservation_waits_for_the_first_transaction_and_is_exceeded()
    {
        var tenant = Guid.NewGuid();
        await using var first = _database.NewContext();
        await using var transaction = await first.Database.BeginTransactionAsync();
        var held = await new QuotaLedger(first).TryReserveAsync(Request(tenant, "op-1", limit: 1));

        var second = ReserveInOwnContextAsync(tenant, "op-2", limit: 1);
        await Task.Delay(300);
        Assert.False(second.IsCompleted);
        await transaction.CommitAsync();

        Assert.Equal(QuotaReserveDecision.Reserved, held.Value.Decision);
        Assert.Equal(QuotaReserveDecision.Exceeded, (await second).Decision);
    }

    [Fact]
    public async Task A_missing_period_row_is_created_once_under_a_race()
    {
        var tenant = Guid.NewGuid();

        var outcomes = await Task.WhenAll(
            Enumerable.Range(0, 10).Select(i => ReserveInOwnContextAsync(tenant, $"op-{i}", limit: 10))
        );

        Assert.All(outcomes, o => Assert.Equal(QuotaReserveDecision.Reserved, o.Decision));
        Assert.Equal(1, await _database.CountCountersAsync(tenant));
        Assert.Equal(10, (await UsageAsync(tenant)).Reserved);
    }

    [Fact]
    public async Task The_same_operation_in_parallel_reserves_once()
    {
        var tenant = Guid.NewGuid();

        var outcomes = await Task.WhenAll(
            Enumerable.Range(0, 6).Select(_ => ReserveInOwnContextAsync(tenant, "op-1", limit: 10))
        );

        Assert.Single(outcomes, o => o.Decision == QuotaReserveDecision.Reserved);
        Assert.Equal(1, (await UsageAsync(tenant)).Reserved);
        Assert.Equal(1, await _database.CountReservationsAsync(tenant));
    }

    [Fact]
    public async Task Expire_and_commit_at_the_same_time_count_once()
    {
        for (var round = 0; round < 10; round++)
        {
            var tenant = Guid.NewGuid();
            var now = DateTime.UtcNow;
            await using (var db = _database.NewContext())
                await new QuotaLedger(db).TryReserveAsync(Request(tenant, "op-1", limit: 5, now.AddSeconds(-1)));

            var commit = CallAsync(l => l.CommitAsync(tenant, Key, "op-1"));
            var expire = CallAsync(l => l.ExpireAsync(now, batchSize: 1000));
            await Task.WhenAll(commit, expire);

            var usage = await UsageAsync(tenant);
            Assert.Equal(0, usage.Reserved);
            Assert.Equal((await commit).IsSuccess ? 1 : 0, usage.Used);
        }
    }

    private QuotaReservationRequest Request(
        Guid tenant,
        string operationId,
        long limit,
        DateTime? expiresAtUtc = null
    ) =>
        QuotaReservationRequest
            .Create(tenant, Key, Period, 1, operationId, limit, QuotaEnforcementMode.Enforce, expiresAtUtc)
            .Value;

    private async Task<QuotaReservationOutcome> ReserveInOwnContextAsync(Guid tenant, string operationId, long limit)
    {
        var result = await CallAsync(l => l.TryReserveAsync(Request(tenant, operationId, limit)));
        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Code : null);
        return result.Value;
    }

    private Task<QuotaUsage> UsageAsync(Guid tenant) => CallAsync(l => l.GetUsageAsync(tenant, Key, Period));

    private async Task<T> CallAsync<T>(Func<IQuotaLedger, Task<T>> call)
    {
        await Task.Yield();
        await using var db = _database.NewContext();
        return await call(new QuotaLedger(db));
    }
}
