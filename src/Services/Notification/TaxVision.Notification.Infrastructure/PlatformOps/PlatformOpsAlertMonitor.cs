using BuildingBlocks.Platform.Ops;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TaxVision.Notification.Application.PlatformOps;
using Wolverine;

namespace TaxVision.Notification.Infrastructure.PlatformOps;

/// <summary>
/// Monitor de operación (decisión del dueño, V2-F8): cada <c>IntervalMinutes</c> revisa outbox, dead letters y jobs de
/// la flota en el Gateway. Cada alerta se despacha con <c>InvokeAsync</c> en su propio scope: el handler corre con su
/// transacción y su outbox (una unidad por alerta).
/// </summary>
internal sealed class PlatformOpsAlertMonitor(
    IServiceScopeFactory scopes,
    IOptions<PlatformOpsAlertOptions> options,
    TimeProvider clock,
    ILogger<PlatformOpsAlertMonitor> logger,
    IJobRunRecorder? recorder = null
) : BackgroundService
{
    /// <summary>Nombre del job en el registro de corridas (V2-F8-L02).</summary>
    public const string JobName = "notification-platform-ops-alerts";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.Enabled)
        {
            logger.LogInformation("PlatformOpsAlertMonitor disabled by config; not running.");
            return;
        }

        var interval = TimeSpan.FromMinutes(Math.Max(1, options.Value.IntervalMinutes));
        using var timer = new PeriodicTimer(interval, clock);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await (recorder ?? NullJobRunRecorder.Instance).RunRecordedAsync(
                    JobName,
                    clock,
                    RoundAsync,
                    stoppingToken
                );
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "PlatformOpsAlertMonitor round failed.");
            }
        }
    }

    private async Task RoundAsync(CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var sweep = new PlatformOpsAlertSweep(
            scope.ServiceProvider.GetRequiredService<IPlatformStatusClient>(),
            scope.ServiceProvider.GetRequiredService<IPlatformOpsAlertThrottle>(),
            RaiseAsync,
            options,
            clock,
            scope.ServiceProvider.GetRequiredService<ILogger<PlatformOpsAlertSweep>>()
        );
        await sweep.RunOnceAsync(ct);
    }

    private async Task RaiseAsync(RaisePlatformOpsAlert alert, CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();
        await bus.InvokeAsync(alert, ct);
    }
}
