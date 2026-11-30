using BuildingBlocks.Quotas;
using BuildingBlocks.Results;
using TaxVision.Connectors.Application.Accounts;

namespace TaxVision.Connectors.Tests.Accounts;

/// <summary>
/// Libro en memoria con las reglas del real: reserva solo si cabe (en Measure reserva igual), misma operación =
/// AlreadyReserved y una unidad confirmada y luego liberada no se reabre. También responde la historia de unidades
/// de un buzón, como el lector EF de la tabla del libro.
/// </summary>
internal sealed class FakeMailboxQuotaLedger : IQuotaLedger, IMailboxCapacityUnits
{
    private readonly Dictionary<(Guid, string, string), Counter> _counters = [];
    private readonly Dictionary<(Guid, string, string), Reservation> _reservations = [];

    public int Calls { get; private set; }

    public long UsedOf(Guid tenantId) => CounterOf(tenantId, MailboxCapacity.Key, UsagePeriod.OngoingKey).Used;

    public long ReservedOf(Guid tenantId) => CounterOf(tenantId, MailboxCapacity.Key, UsagePeriod.OngoingKey).Reserved;

    public Task<Result<QuotaReservationOutcome>> TryReserveAsync(
        QuotaReservationRequest request,
        CancellationToken ct = default
    )
    {
        Calls++;
        var id = (request.TenantId, request.Key, request.OperationId);
        var counter = CounterOf(request.TenantId, request.Key, request.PeriodKey);
        if (_reservations.TryGetValue(id, out var existing) && !existing.IsReopenable)
            return Task.FromResult(
                Result.Success(
                    new QuotaReservationOutcome(
                        QuotaReserveDecision.AlreadyReserved,
                        counter.Usage(request),
                        request.Limit,
                        false,
                        existing.Status
                    )
                )
            );

        var exceeded = request.Limit is { } limit && counter.Used + counter.Reserved + request.Amount > limit;
        if (exceeded && request.Mode == QuotaEnforcementMode.Enforce)
            return Task.FromResult(
                Result.Success(
                    new QuotaReservationOutcome(
                        QuotaReserveDecision.Exceeded,
                        counter.Usage(request),
                        request.Limit,
                        true,
                        null
                    )
                )
            );

        counter.Reserved += request.Amount;
        counter.Sequence++;
        _reservations[id] = new Reservation(request.PeriodKey, request.Amount);
        return Task.FromResult(
            Result.Success(
                new QuotaReservationOutcome(
                    QuotaReserveDecision.Reserved,
                    counter.Usage(request),
                    request.Limit,
                    exceeded,
                    QuotaReservationStatus.Reserved
                )
            )
        );
    }

    public Task<Result<QuotaUsage>> CommitAsync(
        Guid tenantId,
        string key,
        string operationId,
        long? actualAmount = null,
        CancellationToken ct = default
    )
    {
        Calls++;
        if (!_reservations.TryGetValue((tenantId, key, operationId), out var r))
            return NotFound(key, operationId);
        var counter = CounterOf(tenantId, key, r.PeriodKey);
        if (r.Status == QuotaReservationStatus.Reserved)
        {
            r.Status = QuotaReservationStatus.Committed;
            r.Committed = actualAmount ?? r.Amount;
            counter.Reserved -= r.Amount;
            counter.Used += r.Committed.Value;
            counter.Sequence++;
        }
        return Task.FromResult(Result.Success(counter.Usage(tenantId, key, r.PeriodKey)));
    }

    public Task<Result<QuotaUsage>> ReleaseAsync(
        Guid tenantId,
        string key,
        string operationId,
        CancellationToken ct = default
    )
    {
        Calls++;
        if (!_reservations.TryGetValue((tenantId, key, operationId), out var r))
            return NotFound(key, operationId);
        var counter = CounterOf(tenantId, key, r.PeriodKey);
        if (r.Status == QuotaReservationStatus.Reserved)
        {
            r.Status = QuotaReservationStatus.Released;
            counter.Reserved -= r.Amount;
            counter.Sequence++;
        }
        return Task.FromResult(Result.Success(counter.Usage(tenantId, key, r.PeriodKey)));
    }

    public Task<Result<QuotaUsage>> ReleaseUnitAsync(
        Guid tenantId,
        string key,
        string operationId,
        CancellationToken ct = default
    )
    {
        Calls++;
        if (!_reservations.TryGetValue((tenantId, key, operationId), out var r))
            return NotFound(key, operationId);
        var counter = CounterOf(tenantId, key, r.PeriodKey);
        if (r.Status == QuotaReservationStatus.Committed)
        {
            r.Status = QuotaReservationStatus.Released;
            counter.Used -= r.Committed ?? r.Amount;
            counter.Sequence++;
        }
        return Task.FromResult(Result.Success(counter.Usage(tenantId, key, r.PeriodKey)));
    }

    public Task<int> ExpireAsync(DateTime nowUtc, int batchSize = 100, CancellationToken ct = default) =>
        Task.FromResult(0);

    public Task<QuotaUsage> GetUsageAsync(
        Guid tenantId,
        string key,
        string periodKey,
        CancellationToken ct = default
    ) => Task.FromResult(CounterOf(tenantId, key, periodKey).Usage(tenantId, key, periodKey));

    public Task<MailboxUnitHistory> GetAsync(Guid tenantId, Guid accountId, CancellationToken ct)
    {
        var prefix = accountId.ToString("D");
        string? live = null;
        QuotaReservationStatus? liveStatus = null;
        var count = 0;
        foreach (var ((tenant, key, operationId), r) in _reservations)
        {
            if (tenant != tenantId || key != MailboxCapacity.Key)
                continue;
            if (operationId != prefix && !operationId.StartsWith(prefix + ":", StringComparison.Ordinal))
                continue;
            count++;
            if (r.Status is QuotaReservationStatus.Reserved or QuotaReservationStatus.Committed)
                (live, liveStatus) = (operationId, r.Status);
        }
        return Task.FromResult(new MailboxUnitHistory(live, liveStatus, count));
    }

    private static Task<Result<QuotaUsage>> NotFound(string key, string operationId) =>
        Task.FromResult(Result.Failure<QuotaUsage>(QuotaErrors.ReservationNotFound(key, operationId)));

    private Counter CounterOf(Guid tenantId, string key, string periodKey)
    {
        if (!_counters.TryGetValue((tenantId, key, periodKey), out var counter))
            _counters[(tenantId, key, periodKey)] = counter = new Counter();
        return counter;
    }

    private sealed class Counter
    {
        public long Used { get; set; }
        public long Reserved { get; set; }
        public long Sequence { get; set; }

        public QuotaUsage Usage(QuotaReservationRequest request) =>
            Usage(request.TenantId, request.Key, request.PeriodKey);

        public QuotaUsage Usage(Guid tenantId, string key, string periodKey) =>
            new(tenantId, key, periodKey, Used, Reserved, Sequence, DateTime.UtcNow);
    }

    private sealed class Reservation(string periodKey, long amount)
    {
        public string PeriodKey { get; } = periodKey;
        public long Amount { get; } = amount;
        public long? Committed { get; set; }
        public QuotaReservationStatus Status { get; set; } = QuotaReservationStatus.Reserved;

        public bool IsReopenable => Status == QuotaReservationStatus.Released && Committed is null;
    }
}
