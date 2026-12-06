using BuildingBlocks.Infrastructure.Hosting;
using BuildingBlocks.Jobs;
using BuildingBlocks.Platform.Ops;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using TaxVision.PaymentApp.Infrastructure.Persistence;

namespace TaxVision.PaymentApp.Infrastructure.Scheduling;

/// <summary>
/// Base compartida por los jobs periódicos de PaymentApp: timer + lock distribuido (evita
/// que dos réplicas procesen el mismo batch) + scope de DI por iteración. Cada job concreto
/// solo implementa <see cref="RunOnceAsync"/> — mismo patrón que
/// <c>TaxVision.Subscription.Infrastructure.Scheduling.PeriodicSubscriptionJob</c>.
/// </summary>
public abstract class PeriodicPaymentAppJob(
    IServiceScopeFactory scopeFactory,
    IDistributedLockFactory lockFactory,
    ILogger logger,
    TimeSpan interval,
    TimeSpan lockTtl
) : BackgroundService
{
    protected abstract string JobName { get; }

    /// <summary>Una unidad transaccional (BB-3) por ítem: la fila y sus avisos se confirman juntos.</summary>
    protected Task<JobBatchSummary> RunUnitsAsync<TItem>(
        IEnumerable<TItem> items,
        Func<TItem, JobUnitContext<PaymentAppDbContext>, CancellationToken, Task<bool>> work,
        CancellationToken ct
    ) => TransactionalJobUnit.RunEachAsync(scopeFactory, items, work, logger, ct);

    protected abstract Task RunOnceAsync(IServiceProvider services, CancellationToken ct);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Primer tick inmediato — sin esto, un job que resuelve IMessageBus dentro de
        // RunOnceAsync puede ganarle la carrera al arranque de Wolverine y reventar con
        // WolverineHasNotStartedException.
        using (var scope = scopeFactory.CreateScope())
        {
            var lifetime = scope.ServiceProvider.GetRequiredService<IHostApplicationLifetime>();
            await lifetime.WaitForApplicationStartedAsync(stoppingToken);
        }

        using var timer = new PeriodicTimer(interval);
        do
        {
            await RunGuardedIterationAsync(stoppingToken);
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    private async Task RunGuardedIterationAsync(CancellationToken ct)
    {
        try
        {
            await using var handle = await lockFactory.TryAcquireAsync($"job:{JobName}", lockTtl, ct);
            if (handle is null)
            {
                logger.LogDebug("{JobName} skipped this tick: another replica holds the lock.", JobName);
                return;
            }

            using var scope = scopeFactory.CreateScope();
            // V2-F8-L02: cada vuelta que toma el candado queda en el registro de corridas (si la pieza está encendida).
            var recorder = scope.ServiceProvider.GetService<IJobRunRecorder>() ?? NullJobRunRecorder.Instance;
            await recorder.RunRecordedAsync(
                JobName,
                scope.ServiceProvider.GetService<TimeProvider>() ?? TimeProvider.System,
                token => RunOnceAsync(scope.ServiceProvider, token),
                ct
            );
        }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
        {
            logger.LogError(ex, "{JobName} iteration was cancelled by a dependency.", JobName);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "{JobName} iteration failed.", JobName);
        }
    }
}
