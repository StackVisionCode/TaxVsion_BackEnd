using BuildingBlocks.Common;
using BuildingBlocks.Infrastructure.Hosting;
using BuildingBlocks.Platform.Ops;
using BuildingBlocks.Results;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using TaxVision.Tasks.Application.Counters.Abstractions;
using TaxVision.Tasks.Application.Statuses.Abstractions;
using TaxVision.Tasks.Application.Tasks.Abstractions;

namespace TaxVision.Tasks.Infrastructure.Jobs;

/// <summary>Cruza tenants a propósito: no hay actor autenticado, así que las lecturas van con
/// <c>IgnoreQueryFilters()</c>.</summary>
public sealed class CounterReconciliationJob(
    IServiceProvider serviceProvider,
    ILogger<CounterReconciliationJob> logger,
    IJobRunRecorder? recorder = null,
    TimeProvider? clock = null
) : BackgroundService
{
    /// <summary>Nombre del job en el registro de corridas (V2-F8-L02).</summary>
    public const string JobName = "tasks-counter-reconciliation";

    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan ConflictBackoff = TimeSpan.FromMilliseconds(500);
    private const int BatchSize = 200;
    private const int MaxAttempts = 3;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var lifetime = serviceProvider.GetRequiredService<IHostApplicationLifetime>();
        await lifetime.WaitForApplicationStartedAsync(stoppingToken);

        while (!stoppingToken.IsCancellationRequested)
        {
            await RunOnceSafeAsync(stoppingToken);
            try
            {
                await Task.Delay(Interval, stoppingToken);
            }
            catch (TaskCanceledException)
            {
                break;
            }
        }
    }

    // Al arrancar corre a la vez que los otros jobs de Tasks: si alguno toca la misma tarea entre la lectura y
    // el guardado, el RowVersion choca. Se relee en un scope nuevo y se reintenta; no es un fallo real.
    public async Task RunOnceSafeAsync(CancellationToken ct)
    {
        try
        {
            await (recorder ?? NullJobRunRecorder.Instance).RunRecordedAsync(
                JobName,
                clock ?? TimeProvider.System,
                RunWithRetriesAsync,
                ct
            );
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "CounterReconciliationJob iteration failed.");
        }
    }

    private async Task RunWithRetriesAsync(CancellationToken ct)
    {
        for (var attempt = 1; attempt <= MaxAttempts; attempt++)
        {
            try
            {
                await RunOnceAsync(ct);
                return;
            }
            catch (ConflictException) when (attempt < MaxAttempts)
            {
                await Task.Delay(ConflictBackoff, ct);
            }
            catch (ConflictException ex)
            {
                logger.LogWarning(
                    ex,
                    "CounterReconciliationJob kept conflicting with concurrent task updates; the next pass retries."
                );
            }
        }
    }

    private async Task RunOnceAsync(CancellationToken ct)
    {
        using var scope = serviceProvider.CreateScope();
        var correlation = scope.ServiceProvider.GetRequiredService<ICorrelationContext>();

        using (correlation.Push(Guid.NewGuid().ToString("N")))
        {
            var reconciler = scope.ServiceProvider.GetRequiredService<ICounterReconciler>();
            var fixedCount = await reconciler.ReconcileAsync(BatchSize, ct);
            scope.ServiceProvider.GetRequiredService<ITaskMetrics>().RecordReconciliationCorrections(fixedCount);
            if (fixedCount > 0)
                logger.LogInformation("CounterReconciliationJob corrected {Count} task counter(s).", fixedCount);

            // Una tarea que se cruzó con el archivado de su estado vuelve al por defecto de su etapa.
            var released = await scope
                .ServiceProvider.GetRequiredService<IWorkflowStatusRepository>()
                .ReleaseOpenTasksFromArchivedAsync(BatchSize, ct);
            if (released > 0)
                logger.LogInformation(
                    "CounterReconciliationJob moved {Count} open task(s) out of archived statuses.",
                    released
                );
        }
    }
}
