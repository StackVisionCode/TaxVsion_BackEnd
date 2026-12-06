using BuildingBlocks.Results;

namespace TaxVision.Tenant.Domain.Purge;

public enum TenantPurgeRunStatus
{
    InProgress,
    Completed,
    Stalled,
}

/// <summary>
/// V2-F5-L10: saga de purga de una oficina. Nace en la misma unidad que pide la purga (una por oficina), espera el
/// acuse de cada servicio participante y lleva los reintentos. El estado se deriva de los pasos: un acuse tardío
/// completa incluso una corrida estancada.
/// </summary>
public sealed class TenantPurgeRun
{
    private readonly List<TenantPurgeRunStep> _steps = [];

    private TenantPurgeRun() { }

    public Guid Id { get; private set; }

    /// <summary>Oficina purgada.</summary>
    public Guid TenantId { get; private set; }

    public DateTime ClosedAtUtc { get; private set; }
    public DateTime RequestedAtUtc { get; private set; }
    public DateTime LastRequestedAtUtc { get; private set; }
    public int Attempts { get; private set; }

    /// <summary>Cuándo se agotaron los reintentos con servicios sin acuse.</summary>
    public DateTime? StalledAtUtc { get; private set; }

    public IReadOnlyList<TenantPurgeRunStep> Steps => _steps;

    public bool AllCompleted => _steps.All(s => s.IsCompleted);

    public TenantPurgeRunStatus Status =>
        AllCompleted ? TenantPurgeRunStatus.Completed
        : StalledAtUtc.HasValue ? TenantPurgeRunStatus.Stalled
        : TenantPurgeRunStatus.InProgress;

    /// <summary>Fecha del último acuse cuando ya están todos.</summary>
    public DateTime? CompletedAtUtc => AllCompleted ? _steps.Max(s => s.CompletedAtUtc) : null;

    public IReadOnlyList<string> PendingServices => _steps.Where(s => !s.IsCompleted).Select(s => s.Service).ToArray();

    public static Result<TenantPurgeRun> Start(
        Guid tenantId,
        DateTime closedAtUtc,
        IReadOnlyCollection<string> services,
        DateTime nowUtc
    )
    {
        if (tenantId == Guid.Empty || services.Count == 0 || services.Any(string.IsNullOrWhiteSpace))
            return Result.Failure<TenantPurgeRun>(
                new Error("TenantPurge.InvalidRun", "A purge run needs an office and its participants.")
            );

        var run = new TenantPurgeRun
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            ClosedAtUtc = closedAtUtc,
            RequestedAtUtc = nowUtc,
            LastRequestedAtUtc = nowUtc,
            Attempts = 1,
        };
        foreach (var service in services.Distinct(StringComparer.Ordinal))
            run._steps.Add(TenantPurgeRunStep.Expect(run.Id, service));
        return Result.Success(run);
    }

    /// <summary>Registra el acuse de un servicio. Idempotente: el repetido no cambia nada (false).</summary>
    public Result<bool> CompleteStep(
        string service,
        DateTime completedAtUtc,
        long deletedRecords,
        int deletedFiles,
        IReadOnlyCollection<string> retainedLegalExceptions
    )
    {
        var step = _steps.FirstOrDefault(s => string.Equals(s.Service, service, StringComparison.Ordinal));
        if (step is null)
            return Result.Failure<bool>(
                new Error("TenantPurge.UnexpectedParticipant", $"Service '{service}' is not part of this purge.")
            );
        return Result.Success(step.Complete(completedAtUtc, deletedRecords, deletedFiles, retainedLegalExceptions));
    }

    public bool IsRetryDue(DateTime nowUtc, TimeSpan retryAfter) =>
        Status == TenantPurgeRunStatus.InProgress && nowUtc - LastRequestedAtUtc >= retryAfter;

    /// <summary>
    /// Toca reintentar: anota el intento (true) o, si ya se agotaron, deja la corrida estancada (false) para revisión.
    /// </summary>
    public Result<bool> RegisterRetry(DateTime nowUtc, TimeSpan retryAfter, int maxAttempts)
    {
        if (!IsRetryDue(nowUtc, retryAfter))
            return Result.Failure<bool>(new Error("TenantPurge.RetryNotDue", "This purge run is not due for a retry."));

        if (Attempts >= maxAttempts)
        {
            StalledAtUtc = nowUtc;
            return Result.Success(false);
        }

        Attempts++;
        LastRequestedAtUtc = nowUtc;
        return Result.Success(true);
    }
}

/// <summary>Acuse esperado de un servicio en la purga.</summary>
public sealed class TenantPurgeRunStep
{
    public const int ServiceMaxLength = 64;
    public const int RetainedMaxLength = 500;

    private TenantPurgeRunStep() { }

    public Guid Id { get; private set; }
    public Guid RunId { get; private set; }
    public string Service { get; private set; } = default!;
    public DateTime? CompletedAtUtc { get; private set; }
    public long? DeletedRecords { get; private set; }
    public int? DeletedFiles { get; private set; }

    /// <summary>Códigos de excepción legal conservados, separados por coma.</summary>
    public string? RetainedLegalExceptions { get; private set; }

    public bool IsCompleted => CompletedAtUtc.HasValue;

    internal static TenantPurgeRunStep Expect(Guid runId, string service) =>
        new()
        {
            Id = Guid.NewGuid(),
            RunId = runId,
            Service = service,
        };

    internal bool Complete(
        DateTime completedAtUtc,
        long deletedRecords,
        int deletedFiles,
        IReadOnlyCollection<string> retained
    )
    {
        if (IsCompleted)
            return false;

        CompletedAtUtc = completedAtUtc;
        DeletedRecords = deletedRecords;
        DeletedFiles = deletedFiles;
        var codes = string.Join(",", retained.Where(c => !string.IsNullOrWhiteSpace(c)).Distinct());
        RetainedLegalExceptions = codes.Length == 0 ? null : codes[..Math.Min(codes.Length, RetainedMaxLength)];
        return true;
    }
}
