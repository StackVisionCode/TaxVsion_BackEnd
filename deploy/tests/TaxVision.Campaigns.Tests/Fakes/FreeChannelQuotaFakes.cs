using BuildingBlocks.Quotas;
using BuildingBlocks.Results;
using Microsoft.Extensions.Logging;
using TaxVision.Campaigns.Application.FreeChannels;
using TaxVision.Campaigns.Application.FreeChannels.Abstractions;
using TaxVision.Campaigns.Application.Scheduling.Abstractions;
using TaxVision.Campaigns.Domain.FreeChannels;

namespace TaxVision.Campaigns.Tests.Fakes;

/// <summary>
/// Libro de cuota en memoria con las reglas del real: reserva solo si cabe (en Measure reserva igual y lo marca),
/// misma operación = AlreadyReserved, confirmar y liberar repetidos no cambian nada.
/// </summary>
internal sealed class InMemoryQuotaLedger : IQuotaLedger
{
    private readonly Dictionary<(Guid, string, string), Counter> _counters = [];
    private readonly Dictionary<(Guid, string, string), Reservation> _reservations = [];

    public void Seed(Guid tenantId, string key, string periodKey, long used) =>
        CounterOf(tenantId, key, periodKey).Used = used;

    public DateTime? ExpiresAtOf(Guid tenantId, string key, string operationId) =>
        _reservations.TryGetValue((tenantId, key, operationId), out var r) ? r.ExpiresAtUtc : null;

    public QuotaReservationStatus? StatusOf(Guid tenantId, string key, string operationId) =>
        _reservations.TryGetValue((tenantId, key, operationId), out var r) ? r.Status : null;

    public Task<Result<QuotaReservationOutcome>> TryReserveAsync(
        QuotaReservationRequest request,
        CancellationToken ct = default
    )
    {
        var id = (request.TenantId, request.Key, request.OperationId);
        var counter = CounterOf(request.TenantId, request.Key, request.PeriodKey);
        if (
            _reservations.TryGetValue(id, out var existing)
            && existing.Status is QuotaReservationStatus.Reserved or QuotaReservationStatus.Committed
        )
            return Task.FromResult(
                existing.Amount != request.Amount || existing.PeriodKey != request.PeriodKey
                    ? Result.Failure<QuotaReservationOutcome>(
                        QuotaErrors.OperationMismatch(request.Key, request.OperationId)
                    )
                    : Result.Success(
                        new QuotaReservationOutcome(
                            QuotaReserveDecision.AlreadyReserved,
                            counter.Usage(id),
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
                        counter.Usage(id),
                        request.Limit,
                        true,
                        null
                    )
                )
            );

        counter.Reserved += request.Amount;
        counter.Sequence++;
        _reservations[id] = new Reservation(request.PeriodKey, request.Amount) { ExpiresAtUtc = request.ExpiresAtUtc };
        return Task.FromResult(
            Result.Success(
                new QuotaReservationOutcome(
                    QuotaReserveDecision.Reserved,
                    counter.Usage(id),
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
        if (!_reservations.TryGetValue((tenantId, key, operationId), out var reservation))
            return Task.FromResult(Result.Failure<QuotaUsage>(QuotaErrors.ReservationNotFound(key, operationId)));
        var counter = CounterOf(tenantId, key, reservation.PeriodKey);
        if (reservation.Status == QuotaReservationStatus.Reserved)
        {
            var actual = actualAmount ?? reservation.Amount;
            counter.Reserved -= reservation.Amount;
            counter.Used += actual;
            counter.Sequence++;
            reservation.Status = QuotaReservationStatus.Committed;
        }
        return Task.FromResult(Result.Success(counter.Usage((tenantId, key, reservation.PeriodKey))));
    }

    public Task<Result<QuotaUsage>> ReleaseAsync(
        Guid tenantId,
        string key,
        string operationId,
        CancellationToken ct = default
    )
    {
        if (!_reservations.TryGetValue((tenantId, key, operationId), out var reservation))
            return Task.FromResult(Result.Failure<QuotaUsage>(QuotaErrors.ReservationNotFound(key, operationId)));
        var counter = CounterOf(tenantId, key, reservation.PeriodKey);
        if (reservation.Status == QuotaReservationStatus.Reserved)
        {
            counter.Reserved -= reservation.Amount;
            counter.Sequence++;
            reservation.Status = QuotaReservationStatus.Released;
        }
        return Task.FromResult(Result.Success(counter.Usage((tenantId, key, reservation.PeriodKey))));
    }

    public Task<Result<QuotaUsage>> ReleaseUnitAsync(
        Guid tenantId,
        string key,
        string operationId,
        CancellationToken ct = default
    ) => throw new NotSupportedException();

    public Task<int> ExpireAsync(DateTime nowUtc, int batchSize = 100, CancellationToken ct = default) =>
        Task.FromResult(0);

    public Task<QuotaUsage> GetUsageAsync(
        Guid tenantId,
        string key,
        string periodKey,
        CancellationToken ct = default
    ) =>
        // Como el real: un período sin fila devuelve ceros sin fecha.
        Task.FromResult(
            _counters.TryGetValue((tenantId, key, periodKey), out var counter)
                ? counter.Usage((tenantId, key, periodKey))
                : QuotaUsage.Empty(tenantId, key, periodKey)
        );

    private Counter CounterOf(Guid tenantId, string key, string periodKey)
    {
        if (!_counters.TryGetValue((tenantId, key, periodKey), out var counter))
            _counters[(tenantId, key, periodKey)] = counter = new Counter(tenantId, key, periodKey);
        return counter;
    }

    private sealed class Counter(Guid tenantId, string key, string periodKey)
    {
        public long Used { get; set; }
        public long Reserved { get; set; }
        public long Sequence { get; set; }

        public QuotaUsage Usage((Guid, string, string) _) =>
            new(tenantId, key, periodKey, Used, Reserved, Sequence, DateTime.UtcNow);
    }

    private sealed class Reservation(string periodKey, long amount)
    {
        public string PeriodKey { get; } = periodKey;
        public long Amount { get; } = amount;
        public QuotaReservationStatus Status { get; set; } = QuotaReservationStatus.Reserved;
        public DateTime? ExpiresAtUtc { get; init; }
    }
}

/// <summary>Foto de derechos fija de la oficina (sin dato = valores de plataforma).</summary>
internal sealed class FakeFreeChannelEntitlementsReader(FreeChannelEntitlements? entitlements = null)
    : IFreeChannelEntitlementsReader
{
    public FreeChannelEntitlements Entitlements { get; set; } = entitlements ?? FreeChannelEntitlements.Platform;

    public Task<FreeChannelEntitlements> GetAsync(Guid tenantId, CancellationToken ct) => Task.FromResult(Entitlements);
}

/// <summary>Arma la cuota de Push e In-App sobre los dobles de cada prueba.</summary>
internal static class TestFreeChannelQuota
{
    public static FreeChannelQuota Create(
        IQuotaLedger? ledger = null,
        FreeChannelEntitlements? entitlements = null,
        FreeChannelsMode mode = FreeChannelsMode.Measure,
        TimeProvider? clock = null,
        IOfficeTimeZone? zone = null,
        ILogger<FreeChannelQuota>? logger = null,
        FreeChannelUsageThrottle? throttle = null
    )
    {
        var time = clock ?? new FixedClock(TestFreeChannelGuard.Noon);
        return new FreeChannelQuota(
            ledger ?? new InMemoryQuotaLedger(),
            new FakeFreeChannelEntitlementsReader(entitlements),
            zone ?? UnknownOfficeZone.Instance,
            new FakeFreeChannelLimitsReader(TestFreeChannelGuard.Limits(mode)),
            throttle ?? new FreeChannelUsageThrottle(time),
            new FakeCorrelationContext(),
            Microsoft.Extensions.Options.Options.Create(new FreeChannelQuotaOptions()),
            time,
            logger ?? new ListLogger<FreeChannelQuota>()
        );
    }
}
