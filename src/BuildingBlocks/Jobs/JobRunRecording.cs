using BuildingBlocks.Platform.Ops;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace BuildingBlocks.Jobs;

/// <summary>
/// V2-F8-L01: <see cref="TransactionalJobUnit.RunEachAsync{TItem,TDbContext}"/> con registro de la corrida. Una
/// vuelta con alguna unidad fallida cuenta como fallo (<see cref="UnitsFailedCode"/>); los conflictos no, porque el
/// barrido siguiente los retoma.
/// </summary>
public static class JobRunRecording
{
    public const string UnitsFailedCode = "Job.UnitsFailed";

    public static async Task<JobBatchSummary> RunEachRecordedAsync<TItem, TDbContext>(
        this IJobRunRecorder recorder,
        string job,
        TimeProvider clock,
        IServiceScopeFactory scopeFactory,
        IEnumerable<TItem> items,
        Func<TItem, JobUnitContext<TDbContext>, CancellationToken, Task<bool>> work,
        ILogger logger,
        CancellationToken ct
    )
        where TDbContext : DbContext
    {
        var startedAt = clock.GetUtcNow();
        JobBatchSummary summary;
        try
        {
            summary = await TransactionalJobUnit.RunEachAsync(scopeFactory, items, work, logger, ct);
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

        await recorder.RecordAsync(
            job,
            startedAt,
            summary.Failed > 0 ? JobRunOutcome.Failed : JobRunOutcome.Succeeded,
            summary.Failed > 0 ? UnitsFailedCode : null,
            ct
        );
        return summary;
    }
}
