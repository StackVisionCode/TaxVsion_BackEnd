namespace BuildingBlocks.Platform.Ops;

/// <summary>
/// Variante de <see cref="JobRunRecorderExtensions.RunRecordedAsync"/> para las vueltas que devuelven si terminaron
/// (reconciliaciones que paran cuando la dependencia no responde). Una vuelta sin terminar se registra como fallo
/// con <see cref="IncompleteErrorCode"/>; la excepción se registra (solo su tipo) y se relanza; la cancelación del
/// host no se registra. El resultado y las excepciones llegan al job tal cual, con o sin registro.
/// </summary>
public static class JobRunPassExtensions
{
    /// <summary>Código de una vuelta que no terminó porque la dependencia no respondió.</summary>
    public const string IncompleteErrorCode = "JobRun.Incomplete";

    public static async Task<bool> RunRecordedPassAsync(
        this IJobRunRecorder recorder,
        string job,
        TimeProvider clock,
        Func<CancellationToken, Task<bool>> pass,
        CancellationToken ct
    )
    {
        var startedAt = clock.GetUtcNow();
        bool completed;
        try
        {
            completed = await pass(ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            await recorder.RecordAsync(
                job,
                startedAt,
                JobRunOutcome.Failed,
                JobRunRecorderExtensions.ErrorCodeOf(ex),
                CancellationToken.None
            );
            throw;
        }

        if (completed)
            await recorder.RecordAsync(job, startedAt, JobRunOutcome.Succeeded, null, ct);
        else if (!ct.IsCancellationRequested)
            await recorder.RecordAsync(
                job,
                startedAt,
                JobRunOutcome.Failed,
                IncompleteErrorCode,
                CancellationToken.None
            );
        return completed;
    }
}
