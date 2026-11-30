using System.Data.Common;
using BuildingBlocks.Results;
using Microsoft.EntityFrameworkCore;

namespace BuildingBlocks.Quotas;

/// <summary>
/// Implementación EF Core del libro sobre la base del servicio. La invariante «no superar el límite» la garantiza
/// un UPDATE condicional sobre la fila del contador (cero filas = no cabe), sin leer antes ni bloquear rangos. Si ya
/// hay una transacción abierta (la de la operación de negocio) se suma a ella; si no, abre la suya.
/// </summary>
public sealed class QuotaLedger(DbContext db, TimeProvider clock) : IQuotaLedger
{
    public QuotaLedger(DbContext db)
        : this(db, TimeProvider.System) { }

    private DateTime NowUtc => clock.GetUtcNow().UtcDateTime;

    public Task<Result<QuotaReservationOutcome>> TryReserveAsync(
        QuotaReservationRequest request,
        CancellationToken ct = default
    ) => InTransactionAsync(() => ReserveAsync(request, ct), ct);

    public Task<Result<QuotaUsage>> CommitAsync(
        Guid tenantId,
        string key,
        string operationId,
        long? actualAmount = null,
        CancellationToken ct = default
    ) => InTransactionAsync(() => CommitOpenAsync(tenantId, key, operationId, actualAmount, ct), ct);

    public Task<Result<QuotaUsage>> ReleaseAsync(
        Guid tenantId,
        string key,
        string operationId,
        CancellationToken ct = default
    ) => InTransactionAsync(() => ReleaseOpenAsync(tenantId, key, operationId, ct), ct);

    public Task<Result<QuotaUsage>> ReleaseUnitAsync(
        Guid tenantId,
        string key,
        string operationId,
        CancellationToken ct = default
    ) => InTransactionAsync(() => ReleaseCommittedAsync(tenantId, key, operationId, ct), ct);

    public async Task<int> ExpireAsync(DateTime nowUtc, int batchSize = 100, CancellationToken ct = default)
    {
        var due = await db.Set<QuotaReservation>()
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(r =>
                r.Status == QuotaReservationStatus.Reserved && r.ExpiresAtUtc != null && r.ExpiresAtUtc <= nowUtc
            )
            .OrderBy(r => r.ExpiresAtUtc)
            .Take(batchSize)
            .ToListAsync(ct);

        var expired = 0;
        foreach (var reservation in due)
            if (await InTransactionAsync(() => ExpireOneAsync(reservation, ct), ct))
                expired++;
        return expired;
    }

    public async Task<QuotaUsage> GetUsageAsync(
        Guid tenantId,
        string key,
        string periodKey,
        CancellationToken ct = default
    )
    {
        var counter = await Counters(tenantId, key, periodKey).AsNoTracking().FirstOrDefaultAsync(ct);
        return counter?.ToUsage() ?? QuotaUsage.Empty(tenantId, key, periodKey);
    }

    private async Task<Result<QuotaReservationOutcome>> ReserveAsync(
        QuotaReservationRequest request,
        CancellationToken ct
    )
    {
        var existing = await FindAsync(request.TenantId, request.Key, request.OperationId, ct);
        if (existing is not null && !await DiscardIfReopenableAsync(existing, ct))
            return await ReplayAsync(existing, request, ct);

        if (!await InsertReservationAsync(request, ct))
            return await ReplayAsync(
                (await FindAsync(request.TenantId, request.Key, request.OperationId, ct))!,
                request,
                ct
            );

        return await ReserveOnCounterAsync(request, ct);
    }

    // Cabe → reservado. No cabe: en Measure se reserva igual y se marca; en Enforce no queda nada.
    private async Task<Result<QuotaReservationOutcome>> ReserveOnCounterAsync(
        QuotaReservationRequest request,
        CancellationToken ct
    )
    {
        await EnsureCounterAsync(request, ct);
        if (await AddReservedAsync(request, request.Limit, ct) == 1)
            return await OutcomeAsync(request, QuotaReserveDecision.Reserved, limitExceeded: false, ct);

        if (request.Mode == QuotaEnforcementMode.Measure)
        {
            await AddReservedAsync(request, limit: null, ct);
            return await OutcomeAsync(request, QuotaReserveDecision.Reserved, limitExceeded: true, ct);
        }

        await Reservations(request.TenantId, request.Key, request.OperationId).ExecuteDeleteAsync(ct);
        return await OutcomeAsync(request, QuotaReserveDecision.Exceeded, limitExceeded: true, ct);
    }

    private async Task<Result<QuotaReservationOutcome>> ReplayAsync(
        QuotaReservation existing,
        QuotaReservationRequest request,
        CancellationToken ct
    )
    {
        if (existing.Amount != request.Amount || existing.PeriodKey != request.PeriodKey)
            return Result.Failure<QuotaReservationOutcome>(
                QuotaErrors.OperationMismatch(request.Key, request.OperationId)
            );

        var usage = await GetUsageAsync(request.TenantId, request.Key, request.PeriodKey, ct);
        return Result.Success(
            new QuotaReservationOutcome(
                QuotaReserveDecision.AlreadyReserved,
                usage,
                request.Limit,
                LimitExceeded: false,
                existing.Status
            )
        );
    }

    private async Task<Result<QuotaReservationOutcome>> OutcomeAsync(
        QuotaReservationRequest request,
        QuotaReserveDecision decision,
        bool limitExceeded,
        CancellationToken ct
    )
    {
        var usage = await GetUsageAsync(request.TenantId, request.Key, request.PeriodKey, ct);
        QuotaReservationStatus? status =
            decision == QuotaReserveDecision.Exceeded ? null : QuotaReservationStatus.Reserved;
        return Result.Success(new QuotaReservationOutcome(decision, usage, request.Limit, limitExceeded, status));
    }

    private async Task<Result<QuotaUsage>> CommitOpenAsync(
        Guid tenantId,
        string key,
        string operationId,
        long? actualAmount,
        CancellationToken ct
    )
    {
        var reservation = await FindAsync(tenantId, key, operationId, ct);
        if (reservation is null)
            return Result.Failure<QuotaUsage>(QuotaErrors.ReservationNotFound(key, operationId));
        if (reservation.Status == QuotaReservationStatus.Committed)
            return await UsageOfAsync(reservation, ct);
        if (reservation.Status != QuotaReservationStatus.Reserved)
            return NotOpen(reservation);

        var actual = actualAmount ?? reservation.Amount;
        if (actual < 0 || actual > reservation.Amount)
            return Result.Failure<QuotaUsage>(QuotaErrors.CommitExceedsReservation(key, reservation.Amount, actual));

        // Otro proceso la cerró entre la lectura y la escritura: se relee y se decide con su estado.
        if (!await CloseReservedAsync(reservation, QuotaReservationStatus.Committed, actual, ct))
            return await CommitOpenAsync(tenantId, key, operationId, actualAmount, ct);

        await SettleReservedAsync(reservation, actual, ct);
        return await UsageOfAsync(reservation, ct);
    }

    private async Task<Result<QuotaUsage>> ReleaseOpenAsync(
        Guid tenantId,
        string key,
        string operationId,
        CancellationToken ct
    )
    {
        var reservation = await FindAsync(tenantId, key, operationId, ct);
        if (reservation is null)
            return Result.Failure<QuotaUsage>(QuotaErrors.ReservationNotFound(key, operationId));
        if (reservation.Status is QuotaReservationStatus.Released or QuotaReservationStatus.Expired)
            return await UsageOfAsync(reservation, ct);
        if (reservation.Status == QuotaReservationStatus.Committed)
            return NotOpen(reservation);

        if (!await CloseReservedAsync(reservation, QuotaReservationStatus.Released, null, ct))
            return await ReleaseOpenAsync(tenantId, key, operationId, ct);

        await SettleReservedAsync(reservation, usedIncrement: 0, ct);
        return await UsageOfAsync(reservation, ct);
    }

    private async Task<Result<QuotaUsage>> ReleaseCommittedAsync(
        Guid tenantId,
        string key,
        string operationId,
        CancellationToken ct
    )
    {
        var reservation = await FindAsync(tenantId, key, operationId, ct);
        if (reservation is null)
            return Result.Failure<QuotaUsage>(QuotaErrors.ReservationNotFound(key, operationId));
        if (reservation.Status == QuotaReservationStatus.Reserved)
            return NotOpen(reservation);
        if (reservation.Status != QuotaReservationStatus.Committed)
            return await UsageOfAsync(reservation, ct);

        var now = NowUtc;
        var closed = await Reservations(tenantId, key, operationId)
            .Where(r => r.Status == QuotaReservationStatus.Committed)
            .ExecuteUpdateAsync(
                s => s.SetProperty(r => r.Status, QuotaReservationStatus.Released).SetProperty(r => r.ClosedAtUtc, now),
                ct
            );
        if (closed == 0)
            return await ReleaseCommittedAsync(tenantId, key, operationId, ct);

        await ReturnUsedAsync(reservation, reservation.CommittedAmount ?? reservation.Amount, ct);
        return await UsageOfAsync(reservation, ct);
    }

    private async Task<bool> ExpireOneAsync(QuotaReservation reservation, CancellationToken ct)
    {
        if (!await CloseReservedAsync(reservation, QuotaReservationStatus.Expired, null, ct))
            return false;
        await SettleReservedAsync(reservation, usedIncrement: 0, ct);
        return true;
    }

    // Una reserva cerrada sin confirmar se borra para que la misma operación pueda reintentar.
    private async Task<bool> DiscardIfReopenableAsync(QuotaReservation existing, CancellationToken ct)
    {
        if (!existing.IsReopenable)
            return false;
        var deleted = await Reservations(existing.TenantId, existing.Key, existing.OperationId)
            .Where(r =>
                (r.Status == QuotaReservationStatus.Released || r.Status == QuotaReservationStatus.Expired)
                && r.CommittedAmount == null
            )
            .ExecuteDeleteAsync(ct);
        return deleted == 1;
    }

    private async Task<bool> InsertReservationAsync(QuotaReservationRequest request, CancellationToken ct)
    {
        var sql = new QuotaLedgerSql(db).InsertReservation(request.ExpiresAtUtc is not null);
        List<object> parameters =
        [
            request.TenantId,
            request.Key,
            request.OperationId,
            request.PeriodKey,
            request.Amount,
            nameof(QuotaReservationStatus.Reserved),
            NowUtc,
        ];
        if (request.ExpiresAtUtc is { } expiresAtUtc)
            parameters.Add(expiresAtUtc);
        try
        {
            await db.Database.ExecuteSqlRawAsync(sql, parameters, ct);
            return true;
        }
        catch (DbException)
        {
            // Misma operación en paralelo: la clave única ya la tiene otro.
            if (await FindAsync(request.TenantId, request.Key, request.OperationId, ct) is null)
                throw;
            return false;
        }
    }

    // La clave primaria resuelve la carrera: si otro creó la fila del período, se sigue con la suya.
    private async Task EnsureCounterAsync(QuotaReservationRequest request, CancellationToken ct)
    {
        var sql = new QuotaLedgerSql(db).InsertCounterIfMissing;
        try
        {
            await db.Database.ExecuteSqlRawAsync(sql, [request.TenantId, request.Key, request.PeriodKey, NowUtc], ct);
        }
        catch (DbException)
        {
            if (!await Counters(request.TenantId, request.Key, request.PeriodKey).AnyAsync(ct))
                throw;
        }
    }

    private Task<int> AddReservedAsync(QuotaReservationRequest request, long? limit, CancellationToken ct)
    {
        var amount = request.Amount;
        var now = NowUtc;
        var counters = Counters(request.TenantId, request.Key, request.PeriodKey);
        if (limit is { } max)
            counters = counters.Where(c => c.Used + c.Reserved + amount <= max);
        return counters.ExecuteUpdateAsync(
            s =>
                s.SetProperty(c => c.Reserved, c => c.Reserved + amount)
                    .SetProperty(c => c.Sequence, c => c.Sequence + 1)
                    .SetProperty(c => c.UpdatedAtUtc, now),
            ct
        );
    }

    private Task<int> SettleReservedAsync(QuotaReservation reservation, long usedIncrement, CancellationToken ct)
    {
        var reserved = reservation.Amount;
        var now = NowUtc;
        return Counters(reservation.TenantId, reservation.Key, reservation.PeriodKey)
            .ExecuteUpdateAsync(
                s =>
                    s.SetProperty(c => c.Reserved, c => c.Reserved >= reserved ? c.Reserved - reserved : 0)
                        .SetProperty(c => c.Used, c => c.Used + usedIncrement)
                        .SetProperty(c => c.Sequence, c => c.Sequence + 1)
                        .SetProperty(c => c.UpdatedAtUtc, now),
                ct
            );
    }

    private Task<int> ReturnUsedAsync(QuotaReservation reservation, long amount, CancellationToken ct)
    {
        var now = NowUtc;
        return Counters(reservation.TenantId, reservation.Key, reservation.PeriodKey)
            .ExecuteUpdateAsync(
                s =>
                    s.SetProperty(c => c.Used, c => c.Used >= amount ? c.Used - amount : 0)
                        .SetProperty(c => c.Sequence, c => c.Sequence + 1)
                        .SetProperty(c => c.UpdatedAtUtc, now),
                ct
            );
    }

    private async Task<bool> CloseReservedAsync(
        QuotaReservation reservation,
        QuotaReservationStatus status,
        long? committedAmount,
        CancellationToken ct
    )
    {
        var now = NowUtc;
        var closed = await Reservations(reservation.TenantId, reservation.Key, reservation.OperationId)
            .Where(r => r.Status == QuotaReservationStatus.Reserved)
            .ExecuteUpdateAsync(
                s =>
                    s.SetProperty(r => r.Status, status)
                        .SetProperty(r => r.CommittedAmount, committedAmount)
                        .SetProperty(r => r.ClosedAtUtc, now),
                ct
            );
        return closed == 1;
    }

    private async Task<Result<QuotaUsage>> UsageOfAsync(QuotaReservation reservation, CancellationToken ct) =>
        Result.Success(await GetUsageAsync(reservation.TenantId, reservation.Key, reservation.PeriodKey, ct));

    private static Result<QuotaUsage> NotOpen(QuotaReservation reservation) =>
        Result.Failure<QuotaUsage>(
            QuotaErrors.ReservationNotOpen(reservation.Key, reservation.OperationId, reservation.Status)
        );

    private Task<QuotaReservation?> FindAsync(Guid tenantId, string key, string operationId, CancellationToken ct) =>
        Reservations(tenantId, key, operationId).AsNoTracking().FirstOrDefaultAsync(ct);

    private IQueryable<QuotaReservation> Reservations(Guid tenantId, string key, string operationId) =>
        db.Set<QuotaReservation>()
            .IgnoreQueryFilters()
            .Where(r => r.TenantId == tenantId && r.Key == key && r.OperationId == operationId);

    private IQueryable<QuotaCounter> Counters(Guid tenantId, string key, string periodKey) =>
        db.Set<QuotaCounter>()
            .IgnoreQueryFilters()
            .Where(c => c.TenantId == tenantId && c.Key == key && c.PeriodKey == periodKey);

    private async Task<T> InTransactionAsync<T>(Func<Task<T>> work, CancellationToken ct)
    {
        if (db.Database.CurrentTransaction is not null)
            return await work();

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var result = await work();
        await transaction.CommitAsync(ct);
        return result;
    }
}
