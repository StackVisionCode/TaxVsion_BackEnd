using BuildingBlocks.Quotas;
using Xunit;

namespace TaxVision.BuildingBlocks.Tests.Integration.Quotas;

/// <summary>
/// Libro de cuota contra SQL Server: reservar, confirmar con la cantidad real, liberar, idempotencia por
/// <c>OperationId</c>, límite nulo = ilimitado y modo de medición. Esquema propio por clase, borrado al terminar.
/// </summary>
public sealed class QuotaLedgerTests : IAsyncLifetime
{
    private const string Key = "signature.requests_per_period";
    private const string Period = "2026-11-15";

    private readonly QuotaLedgerDatabase _database = new(BuildingBlocksTestDatabase.NewSchema("quota"));
    private readonly Guid _tenant = Guid.NewGuid();

    public Task InitializeAsync() => _database.CreateAsync();

    public Task DisposeAsync() => _database.DropAsync();

    [Fact]
    public async Task Reserving_counts_as_reserved_and_commit_moves_the_real_amount_to_used()
    {
        var reserved = await ReserveAsync("op-1", amount: 3, limit: 10);
        var committed = await LedgerCall(l => l.CommitAsync(_tenant, Key, "op-1", actualAmount: 2));

        Assert.Equal(QuotaReserveDecision.Reserved, reserved.Decision);
        Assert.Equal(3, reserved.Usage.Reserved);
        Assert.True(committed.IsSuccess);
        Assert.Equal(2, committed.Value.Used);
        Assert.Equal(0, committed.Value.Reserved);
        Assert.True(committed.Value.Sequence > reserved.Usage.Sequence);
    }

    [Fact]
    public async Task Commit_without_an_amount_uses_the_reserved_amount()
    {
        await ReserveAsync("op-1", amount: 4, limit: null);

        var committed = await LedgerCall(l => l.CommitAsync(_tenant, Key, "op-1"));

        Assert.Equal(4, committed.Value.Used);
    }

    [Fact]
    public async Task Commit_with_more_than_reserved_is_rejected()
    {
        await ReserveAsync("op-1", amount: 2, limit: 10);

        var committed = await LedgerCall(l => l.CommitAsync(_tenant, Key, "op-1", actualAmount: 3));

        Assert.Equal(QuotaErrors.CommitExceedsReservationCode, committed.Error.Code);
        Assert.Equal(2, (await UsageAsync()).Reserved);
    }

    [Fact]
    public async Task Release_returns_the_reserved_units()
    {
        await ReserveAsync("op-1", amount: 5, limit: 10);

        var released = await LedgerCall(l => l.ReleaseAsync(_tenant, Key, "op-1"));
        var again = await LedgerCall(l => l.ReleaseAsync(_tenant, Key, "op-1"));

        Assert.Equal(0, released.Value.Reserved);
        Assert.Equal(0, released.Value.Used);
        Assert.True(again.IsSuccess);
    }

    [Fact]
    public async Task Repeating_the_same_operation_does_not_consume_twice()
    {
        var first = await ReserveAsync("op-1", amount: 1, limit: 10);
        var second = await ReserveAsync("op-1", amount: 1, limit: 10);
        await LedgerCall(l => l.CommitAsync(_tenant, Key, "op-1"));
        var afterCommit = await ReserveAsync("op-1", amount: 1, limit: 10);
        var commitAgain = await LedgerCall(l => l.CommitAsync(_tenant, Key, "op-1"));

        Assert.Equal(QuotaReserveDecision.Reserved, first.Decision);
        Assert.Equal(QuotaReserveDecision.AlreadyReserved, second.Decision);
        Assert.Equal(QuotaReserveDecision.AlreadyReserved, afterCommit.Decision);
        Assert.Equal(QuotaReservationStatus.Committed, afterCommit.ReservationStatus);
        Assert.Equal(1, commitAgain.Value.Used);
        Assert.Equal(0, commitAgain.Value.Reserved);
        Assert.Equal(1, await _database.CountReservationsAsync(_tenant));
    }

    [Fact]
    public async Task Repeating_the_operation_with_another_amount_is_an_error()
    {
        await ReserveAsync("op-1", amount: 1, limit: 10);

        var other = await LedgerCall(l => l.TryReserveAsync(Request("op-1", amount: 2, limit: 10)));

        Assert.Equal(QuotaErrors.OperationMismatchCode, other.Error.Code);
        Assert.Equal(1, (await UsageAsync()).Reserved);
    }

    [Fact]
    public async Task Over_the_limit_is_exceeded_and_leaves_no_reservation()
    {
        await ReserveAsync("op-1", amount: 2, limit: 3);

        var exceeded = await ReserveAsync("op-2", amount: 2, limit: 3);

        Assert.Equal(QuotaReserveDecision.Exceeded, exceeded.Decision);
        Assert.False(exceeded.IsAllowed);
        Assert.True(exceeded.LimitExceeded);
        Assert.Equal(2, exceeded.Usage.Reserved);
        Assert.Equal(3, exceeded.Limit);
        Assert.Equal(1, await _database.CountReservationsAsync(_tenant));
    }

    [Fact]
    public async Task A_zero_limit_denies_everything()
    {
        var exceeded = await ReserveAsync("op-1", amount: 1, limit: 0);

        Assert.Equal(QuotaReserveDecision.Exceeded, exceeded.Decision);
    }

    [Fact]
    public async Task A_null_limit_is_unlimited_and_still_counts()
    {
        var reserved = await ReserveAsync("op-1", amount: 1_000_000, limit: null);

        Assert.Equal(QuotaReserveDecision.Reserved, reserved.Decision);
        Assert.False(reserved.LimitExceeded);
        Assert.Equal(1_000_000, (await UsageAsync()).Reserved);
    }

    [Fact]
    public async Task Measure_mode_counts_and_flags_what_it_would_deny()
    {
        await ReserveAsync("op-1", amount: 1, limit: 1);

        var measured = await LedgerCall(l =>
            l.TryReserveAsync(Request("op-2", amount: 1, limit: 1, mode: QuotaEnforcementMode.Measure))
        );

        Assert.Equal(QuotaReserveDecision.Reserved, measured.Value.Decision);
        Assert.True(measured.Value.LimitExceeded);
        Assert.Equal(2, (await UsageAsync()).Reserved);
    }

    [Fact]
    public async Task Release_unit_frees_capacity_once()
    {
        await ReserveAsync("mailbox-1", amount: 1, limit: 2);
        await LedgerCall(l => l.CommitAsync(_tenant, Key, "mailbox-1"));

        var released = await LedgerCall(l => l.ReleaseUnitAsync(_tenant, Key, "mailbox-1"));
        var again = await LedgerCall(l => l.ReleaseUnitAsync(_tenant, Key, "mailbox-1"));

        Assert.Equal(0, released.Value.Used);
        Assert.True(again.IsSuccess);
        Assert.Equal(0, again.Value.Used);
    }

    [Fact]
    public async Task Release_of_a_committed_operation_is_rejected()
    {
        await ReserveAsync("op-1", amount: 1, limit: 2);
        await LedgerCall(l => l.CommitAsync(_tenant, Key, "op-1"));

        var released = await LedgerCall(l => l.ReleaseAsync(_tenant, Key, "op-1"));

        Assert.Equal(QuotaErrors.ReservationNotOpenCode, released.Error.Code);
    }

    [Fact]
    public async Task Expire_releases_overdue_reservations_and_they_cannot_be_committed()
    {
        var now = DateTime.UtcNow;
        await LedgerCall(l =>
            l.TryReserveAsync(Request("op-1", amount: 2, limit: 5, expiresAtUtc: now.AddMinutes(-1)))
        );
        await LedgerCall(l => l.TryReserveAsync(Request("op-2", amount: 1, limit: 5, expiresAtUtc: now.AddHours(1))));

        var expired = await LedgerCall(l => l.ExpireAsync(now, batchSize: 50));
        var committed = await LedgerCall(l => l.CommitAsync(_tenant, Key, "op-1"));

        Assert.Equal(1, expired);
        Assert.Equal(QuotaErrors.ReservationNotOpenCode, committed.Error.Code);
        Assert.Equal(1, (await UsageAsync()).Reserved);
    }

    [Fact]
    public async Task A_released_operation_can_reserve_again()
    {
        await ReserveAsync("op-1", amount: 1, limit: 1);
        await LedgerCall(l => l.ReleaseAsync(_tenant, Key, "op-1"));

        var again = await ReserveAsync("op-1", amount: 1, limit: 1);

        Assert.Equal(QuotaReserveDecision.Reserved, again.Decision);
        Assert.Equal(1, (await UsageAsync()).Reserved);
    }

    [Fact]
    public async Task A_rolled_back_business_transaction_leaves_nothing()
    {
        await using (var db = _database.NewContext())
        {
            await using var transaction = await db.Database.BeginTransactionAsync();
            var reserved = await new QuotaLedger(db).TryReserveAsync(Request("op-1", amount: 1, limit: 1));
            Assert.Equal(QuotaReserveDecision.Reserved, reserved.Value.Decision);
            await transaction.RollbackAsync();
        }

        Assert.Equal(0, (await UsageAsync()).Reserved);
        Assert.Equal(0, await _database.CountReservationsAsync(_tenant));
    }

    [Fact]
    public async Task Unknown_operations_are_not_found()
    {
        var committed = await LedgerCall(l => l.CommitAsync(_tenant, Key, "missing"));

        Assert.Equal(QuotaErrors.ReservationNotFoundCode, committed.Error.Code);
    }

    [Fact]
    public async Task Usage_of_an_untouched_period_is_zero()
    {
        var usage = await UsageAsync();

        Assert.Equal(0, usage.Used);
        Assert.Equal(0, usage.Reserved);
        Assert.Equal(0, usage.Sequence);
        Assert.Null(usage.UpdatedAtUtc);
    }

    private QuotaReservationRequest Request(
        string operationId,
        long amount,
        long? limit,
        QuotaEnforcementMode mode = QuotaEnforcementMode.Enforce,
        DateTime? expiresAtUtc = null
    ) => QuotaReservationRequest.Create(_tenant, Key, Period, amount, operationId, limit, mode, expiresAtUtc).Value;

    private async Task<QuotaReservationOutcome> ReserveAsync(string operationId, long amount, long? limit)
    {
        var result = await LedgerCall(l => l.TryReserveAsync(Request(operationId, amount, limit)));
        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Code : null);
        return result.Value;
    }

    private Task<QuotaUsage> UsageAsync() => LedgerCall(l => l.GetUsageAsync(_tenant, Key, Period));

    private async Task<T> LedgerCall<T>(Func<IQuotaLedger, Task<T>> call)
    {
        await using var db = _database.NewContext();
        return await call(new QuotaLedger(db));
    }
}
