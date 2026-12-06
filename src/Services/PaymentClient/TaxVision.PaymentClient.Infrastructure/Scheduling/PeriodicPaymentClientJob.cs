using BuildingBlocks.Infrastructure.Hosting;
using BuildingBlocks.Platform.Ops;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace TaxVision.PaymentClient.Infrastructure.Scheduling;

/// <summary>
/// Base compartida por los jobs periódicos de PaymentClient: timer + lock distribuido (evita
/// que dos réplicas procesen el mismo batch) + scope de DI por iteración. Cada job concreto
/// solo implementa <see cref="RunOnceAsync"/> — copia propia (no compartida vía ensamblado)
/// de <c>TaxVision.PaymentApp.Infrastructure.Scheduling.PeriodicPaymentAppJob</c>, mismo
/// patrón, microservicio separado.
/// </summary>
public abstract class PeriodicPaymentClientJob(
    IServiceScopeFactory scopeFactory,
    IDistributedLockFactory lockFactory,
    ILogger logger,
    TimeSpan interval,
    TimeSpan lockTtl
) : BackgroundService
{
    protected abstract string JobName { get; }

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
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "{JobName} iteration failed.", JobName);
        }
    }
}
