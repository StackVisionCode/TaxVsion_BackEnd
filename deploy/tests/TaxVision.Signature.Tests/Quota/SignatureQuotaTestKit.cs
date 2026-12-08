using BuildingBlocks.Quotas;
using BuildingBlocks.Results;
using BuildingBlocks.TimeZones;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.Signature.Application.Abstractions;
using TaxVision.Signature.Application.Limits;
using TaxVision.Signature.Application.Quota;
using TaxVision.Signature.Application.Requests.Commands.Cancel;
using TaxVision.Signature.Application.Requests.Commands.CancelSchedule;
using TaxVision.Signature.Application.Requests.Commands.ScheduleSend;
using TaxVision.Signature.Application.Requests.Commands.Send;
using TaxVision.Signature.Domain.Quota;
using TaxVision.Signature.Domain.Requests;
using TaxVision.Signature.Domain.Requests.ValueObjects;
using TaxVision.Signature.Domain.Settings;
using TaxVision.Signature.Tests.Application.Offboarding;
using TaxVision.Signature.Tests.Delivery;
using TaxVision.Signature.Tests.StorageSpace;

namespace TaxVision.Signature.Tests.Quota;

/// <summary>Arma la cuota de solicitudes de firma y los casos de uso sobre dobles en memoria.</summary>
internal sealed class SignatureQuotaHarness
{
    public static readonly DateTime Noon = new(2026, 11, 15, 12, 0, 0, DateTimeKind.Utc);

    public Guid Tenant { get; } = Guid.NewGuid();
    public Guid Author { get; } = Guid.NewGuid();
    public InMemoryQuotaLedger Ledger { get; } = new();
    public InMemorySignatureLimits Limits { get; } = new();
    public FixedClock Clock { get; } = new(Noon);
    public CapturingBus Bus { get; } = new();
    public FakeStorageSpace Space { get; } = new();
    public InMemoryFiles Files { get; } = new();
    public ListLogger<SignatureRequestQuota> Logger { get; } = new();
    public SignatureQuotaOptions Options { get; } = new();
    public FixedSignatureQuotaMode Mode { get; } = new();

    public SignatureUsagePublisher Publisher { get; }

    public SignatureQuotaHarness(SignatureQuotaMode mode = SignatureQuotaMode.Enforce, long? limit = null)
    {
        Mode.Value = mode;
        Publisher = new SignatureUsagePublisher(Clock);
        SetLimit(limit);
    }

    public SignatureRequestQuota Quota() =>
        new(
            Ledger,
            Limits,
            new UtcOffice(),
            Publisher,
            new FixedCorrelation(),
            Microsoft.Extensions.Options.Options.Create(Options),
            Mode,
            Clock,
            Logger
        );

    /// <summary>Límite del plan proyectado (null = ilimitado) con el ancla de la suscripción el día 1.</summary>
    public void SetLimit(long? limit)
    {
        var projection = TenantSignatureLimits.Create(Tenant);
        projection.ApplyIfNewer(
            "pro",
            1,
            TenantSignatureLimits.FallbackMaxDocumentsPerRequest,
            TenantSignatureLimits.FallbackMaxSignersPerRequest,
            TenantSignatureLimits.FallbackMaxPdfBytes,
            TenantSignatureLimits.FallbackMaxPagesPerDocument,
            TenantSignatureLimits.FallbackMaxTokenHours,
            TenantSignatureLimits.FallbackMinRetentionYears,
            TenantSignatureLimits.FallbackPurgeAllowed,
            TenantSignatureLimits.FallbackChannels,
            limit,
            new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            Noon
        );
        Limits.Add(projection);
    }

    public QuotaUsage UsageOf(string periodKey) =>
        Ledger.GetUsageAsync(Tenant, SignatureRequestQuota.Key, periodKey).GetAwaiter().GetResult();

    public QuotaUsage CurrentUsage() => UsageOf("2026-11-01");

    public Task<Result> SendAsync(SignatureRequest request, Guid? sentBy = null) =>
        SendSignatureRequestHandler.Handle(
            new SendSignatureRequestCommand(Tenant, request.Id, sentBy),
            new SingleRequestRepository(request),
            new QuotaTokens(),
            new CountingUnitOfWork(),
            Bus,
            new FixedCorrelation(),
            new RecordingListCache(),
            new UtcOffice(),
            Quota(),
            new(Space, Files),
            CancellationToken.None
        );

    public Task<Result> ScheduleAsync(SignatureRequest request, DateTime atUtc) =>
        ScheduleSendHandler.Handle(
            new ScheduleSendCommand(Tenant, request.Id, atUtc),
            new SingleRequestRepository(request),
            new CountingUnitOfWork(),
            new RecordingListCache(),
            Quota(),
            new(Space, Files),
            Bus,
            new FixedCorrelation(),
            CancellationToken.None
        );

    public Task<Result> CancelScheduleAsync(SignatureRequest request) =>
        CancelScheduleHandler.Handle(
            new CancelScheduleCommand(Tenant, request.Id),
            new SingleRequestRepository(request),
            new CountingUnitOfWork(),
            new RecordingListCache(),
            Quota(),
            Bus,
            new FixedCorrelation(),
            CancellationToken.None
        );

    public Task<Result> CancelAsync(SignatureRequest request) =>
        CancelSignatureRequestHandler.Handle(
            new CancelSignatureRequestCommand(Tenant, request.Id, Author, "Author", null),
            new SingleRequestRepository(request),
            new CountingUnitOfWork(),
            Bus,
            new FixedCorrelation(),
            Quota(),
            CancellationToken.None
        );

    /// <summary>Borrador listo para enviar con <paramref name="documents"/> documentos y <paramref name="signers"/> firmantes.</summary>
    public SignatureRequest Ready(int documents = 1, int signers = 1)
    {
        var request = PreparerRequests.Draft(Tenant, Author);
        for (var extra = 1; extra < documents; extra++)
            request.AddDocument(TestSignatureLimits.Default, Guid.NewGuid(), $"Form {extra}");
        var signerIds = new List<Guid>();
        for (var index = 0; index < signers; index++)
            signerIds.Add(
                request
                    .AddSigner(
                        TestSignatureLimits.Default,
                        SignerEmail.Create($"signer{index}@example.test").Value,
                        SignerFullName.Create($"Signer Number {index}").Value,
                        null
                    )
                    .Value.Id
            );
        var hash = 'a';
        foreach (var document in request.Documents.ToList())
        {
            request.AttachVerifiedDocument(
                document.Id,
                VerifiedDocument.Create(PreparerRequests.Hash(hash++), 5).Value
            );
            for (var index = 0; index < signerIds.Count; index++)
                Assert.True(
                    request
                        .PlaceField(
                            TestSignatureLimits.MaxFieldsPerSigner,
                            signerIds[index],
                            document.Id,
                            SignatureFieldKind.Signature,
                            FieldPosition.Create(1, 0.1, 0.1 + index * 0.1, 0.2, 0.05).Value,
                            null,
                            true
                        )
                        .IsSuccess
                );
        }

        return request;
    }

    private sealed class QuotaTokens : ISigningTokenService
    {
        public string Issue(SigningTokenPayload payload) => "token";

        public Result<SigningTokenPayload> Verify(string token) => throw new NotSupportedException();
    }

    private sealed class UtcOffice : IOfficeTimeZone
    {
        public Task<ResolvedTimeZone> ResolveAsync(Guid tenantId, CancellationToken ct) =>
            Task.FromResult(ResolvedTimeZone.Utc);
    }
}

/// <summary>Proyección del plan en memoria.</summary>
internal sealed class InMemorySignatureLimits : ITenantSignatureLimitsRepository
{
    private readonly Dictionary<Guid, TenantSignatureLimits> _byTenant = [];

    public Task<TenantSignatureLimits?> GetByTenantIdAsync(Guid tenantId, CancellationToken ct = default) =>
        Task.FromResult(_byTenant.GetValueOrDefault(tenantId));

    public void Add(TenantSignatureLimits limits) => _byTenant[limits.TenantId] = limits;
}

/// <summary>Modo de la cuota que en producción sale de la política en la base.</summary>
internal sealed class FixedSignatureQuotaMode(SignatureQuotaMode value = SignatureQuotaMode.Measure)
    : ISignatureQuotaModeReader
{
    public SignatureQuotaMode Value { get; set; } = value;

    public Task<SignatureQuotaMode> GetAsync(CancellationToken ct) => Task.FromResult(Value);

    public void Invalidate() { }
}

internal sealed class FixedClock(DateTime nowUtc) : TimeProvider
{
    public DateTime NowUtc { get; set; } = nowUtc;

    public override DateTimeOffset GetUtcNow() => new(NowUtc, TimeSpan.Zero);
}

internal sealed class ListLogger<T> : ILogger<T>
{
    public List<string> Messages { get; } = [];

    public IDisposable? BeginScope<TState>(TState state)
        where TState : notnull => NullLogger.Instance.BeginScope(state);

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(
        LogLevel logLevel,
        EventId eventId,
        TState state,
        Exception? exception,
        Func<TState, Exception?, string> formatter
    ) => Messages.Add(formatter(state, exception));
}

/// <summary>
/// Libro de cuota en memoria con las reglas del real: reserva solo si cabe (en Measure reserva igual y lo marca),
/// misma operación = AlreadyReserved, otra cantidad o período = OperationMismatch, confirmar y liberar repetidos no
/// cambian nada y una reserva liberada se puede volver a abrir.
/// </summary>
internal sealed class InMemoryQuotaLedger : IQuotaLedger
{
    private readonly Dictionary<(Guid, string, string), Counter> _counters = [];
    private readonly Dictionary<(Guid, string, string), Reservation> _reservations = [];

    public int Calls { get; private set; }

    public void Seed(Guid tenantId, string key, string periodKey, long used) =>
        CounterOf(tenantId, key, periodKey).Used = used;

    public QuotaReservationStatus? StatusOf(Guid tenantId, string key, string operationId) =>
        _reservations.TryGetValue((tenantId, key, operationId), out var r) ? r.Status : null;

    public string? PeriodOf(Guid tenantId, string key, string operationId) =>
        _reservations.TryGetValue((tenantId, key, operationId), out var r) ? r.PeriodKey : null;

    public DateTime? ExpiresAtOf(Guid tenantId, string key, string operationId) =>
        _reservations.TryGetValue((tenantId, key, operationId), out var r) ? r.ExpiresAtUtc : null;

    public Task<Result<QuotaReservationOutcome>> TryReserveAsync(
        QuotaReservationRequest request,
        CancellationToken ct = default
    )
    {
        Calls++;
        var id = (request.TenantId, request.Key, request.OperationId);
        if (
            _reservations.TryGetValue(id, out var existing)
            && existing.Status is QuotaReservationStatus.Reserved or QuotaReservationStatus.Committed
        )
        {
            if (existing.Amount != request.Amount || existing.PeriodKey != request.PeriodKey)
                return Task.FromResult(
                    Result.Failure<QuotaReservationOutcome>(
                        QuotaErrors.OperationMismatch(request.Key, request.OperationId)
                    )
                );
            var same = CounterOf(request.TenantId, request.Key, request.PeriodKey);
            return Task.FromResult(
                Result.Success(
                    new QuotaReservationOutcome(
                        QuotaReserveDecision.AlreadyReserved,
                        same.Usage(),
                        request.Limit,
                        false,
                        existing.Status
                    )
                )
            );
        }

        var counter = CounterOf(request.TenantId, request.Key, request.PeriodKey);
        var exceeded = request.Limit is { } limit && counter.Used + counter.Reserved + request.Amount > limit;
        if (exceeded && request.Mode == QuotaEnforcementMode.Enforce)
            return Task.FromResult(
                Result.Success(
                    new QuotaReservationOutcome(
                        QuotaReserveDecision.Exceeded,
                        counter.Usage(),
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
                    counter.Usage(),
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
        if (!_reservations.TryGetValue((tenantId, key, operationId), out var reservation))
            return Task.FromResult(Result.Failure<QuotaUsage>(QuotaErrors.ReservationNotFound(key, operationId)));
        var counter = CounterOf(tenantId, key, reservation.PeriodKey);
        if (reservation.Status == QuotaReservationStatus.Reserved)
        {
            counter.Reserved -= reservation.Amount;
            counter.Used += actualAmount ?? reservation.Amount;
            counter.Sequence++;
            reservation.Status = QuotaReservationStatus.Committed;
        }
        return Task.FromResult(Result.Success(counter.Usage()));
    }

    public Task<Result<QuotaUsage>> ReleaseAsync(
        Guid tenantId,
        string key,
        string operationId,
        CancellationToken ct = default
    )
    {
        Calls++;
        if (!_reservations.TryGetValue((tenantId, key, operationId), out var reservation))
            return Task.FromResult(Result.Failure<QuotaUsage>(QuotaErrors.ReservationNotFound(key, operationId)));
        var counter = CounterOf(tenantId, key, reservation.PeriodKey);
        if (reservation.Status == QuotaReservationStatus.Reserved)
        {
            counter.Reserved -= reservation.Amount;
            counter.Sequence++;
            reservation.Status = QuotaReservationStatus.Released;
        }
        return Task.FromResult(Result.Success(counter.Usage()));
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
        Task.FromResult(
            _counters.TryGetValue((tenantId, key, periodKey), out var counter)
                ? counter.Usage()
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

        public QuotaUsage Usage() => new(tenantId, key, periodKey, Used, Reserved, Sequence, DateTime.UtcNow);
    }

    private sealed class Reservation(string periodKey, long amount)
    {
        public string PeriodKey { get; } = periodKey;
        public long Amount { get; } = amount;
        public QuotaReservationStatus Status { get; set; } = QuotaReservationStatus.Reserved;
        public DateTime? ExpiresAtUtc { get; init; }
    }
}

/// <summary>Cuota apagada para las pruebas que no miran la cuota.</summary>
internal static class TestSignatureQuota
{
    public static SignatureRequestQuota Off() => new SignatureQuotaHarness(SignatureQuotaMode.Off).Quota();
}
