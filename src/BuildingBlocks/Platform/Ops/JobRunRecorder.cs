using Microsoft.Extensions.Logging;

namespace BuildingBlocks.Platform.Ops;

/// <summary>
/// V2-F8-L01: guarda la última corrida de cada job del servicio con su duración, resultado, código de error y los
/// fallos seguidos (se ponen en cero con un éxito). Caduca a los 30 días. Si el almacén falla, solo deja un aviso.
/// </summary>
public sealed class JobRunRecorder(
    string serviceName,
    IJobRunStore store,
    TimeProvider clock,
    ILogger<JobRunRecorder> logger
) : IJobRunRecorder
{
    public const int MaxErrorCodeLength = 200;

    public string ServiceName { get; } = serviceName;

    public async Task RecordAsync(
        string job,
        DateTimeOffset startedAtUtc,
        JobRunOutcome outcome,
        string? errorCode,
        CancellationToken ct = default
    )
    {
        try
        {
            var finishedAt = clock.GetUtcNow();
            var previous = await store.GetAsync(ServiceName, job, ct);
            var failed = outcome == JobRunOutcome.Failed;
            var snapshot = new JobRunSnapshot(
                ServiceName,
                job,
                startedAtUtc,
                finishedAt,
                Math.Max(0, (long)(finishedAt - startedAtUtc).TotalMilliseconds),
                outcome,
                failed ? Truncate(errorCode) : null,
                failed ? (previous?.ConsecutiveFailures ?? 0) + 1 : 0,
                failed ? previous?.LastSucceededAtUtc : finishedAt
            );
            await store.SaveAsync(snapshot, JobRunKeys.TimeToLive, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "The run of job {Job} could not be recorded.", job);
        }
    }

    private static string? Truncate(string? code) =>
        code is { Length: > MaxErrorCodeLength } ? code[..MaxErrorCodeLength] : code;
}

/// <summary>Envoltorio para el patrón de jobs de la casa (<c>BackgroundService</c> con su ciclo).</summary>
public static class JobRunRecorderExtensions
{
    /// <summary>
    /// Corre una vuelta del job y registra el resultado. La excepción se registra (solo su tipo) y se relanza para
    /// que el job decida como hoy; la cancelación del host no se registra.
    /// </summary>
    public static async Task RunRecordedAsync(
        this IJobRunRecorder recorder,
        string job,
        TimeProvider clock,
        Func<CancellationToken, Task> work,
        CancellationToken ct
    )
    {
        var startedAt = clock.GetUtcNow();
        try
        {
            await work(ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            await recorder.RecordAsync(job, startedAt, JobRunOutcome.Failed, ErrorCodeOf(ex), CancellationToken.None);
            throw;
        }

        await recorder.RecordAsync(job, startedAt, JobRunOutcome.Succeeded, null, ct);
    }

    /// <summary>Código de error de una excepción: solo su tipo, nunca el mensaje (puede traer datos).</summary>
    public static string ErrorCodeOf(Exception ex) => ex.GetType().FullName ?? ex.GetType().Name;
}

/// <summary>Para servicios sin la pieza encendida: no registra nada.</summary>
public sealed class NullJobRunRecorder : IJobRunRecorder
{
    public static readonly NullJobRunRecorder Instance = new();

    public Task RecordAsync(
        string job,
        DateTimeOffset startedAtUtc,
        JobRunOutcome outcome,
        string? errorCode,
        CancellationToken ct = default
    ) => Task.CompletedTask;
}
