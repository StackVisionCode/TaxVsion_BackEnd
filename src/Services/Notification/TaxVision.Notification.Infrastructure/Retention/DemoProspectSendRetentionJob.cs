using BuildingBlocks.Infrastructure.Hosting;
using BuildingBlocks.Platform;
using BuildingBlocks.Platform.Ops;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace TaxVision.Notification.Infrastructure.Retention;

/// <summary>
/// NR-17: cada hora borra los registros de los correos de la demo pública vencidos. Sin candado: borrar lo vencido
/// dos veces no cambia nada.
/// </summary>
internal sealed class DemoProspectSendRetentionJob(
    IServiceProvider serviceProvider,
    IOptions<NotificationRetentionOptions> options,
    TimeProvider timeProvider,
    ILogger<DemoProspectSendRetentionJob> logger,
    IJobRunRecorder? recorder = null
) : BackgroundService
{
    /// <summary>Nombre del job en el registro de corridas (V2-F8-L02).</summary>
    public const string JobName = "notification-demo-prospect-retention";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var settings = options.Value;
        if (!settings.Enabled)
            return;

        var lifetime = serviceProvider.GetRequiredService<IHostApplicationLifetime>();
        await lifetime.WaitForApplicationStartedAsync(stoppingToken);

        await RunOnceAsync(settings.BatchSize, stoppingToken);
        using var timer = new PeriodicTimer(DemoProspectRetention.SweepInterval, timeProvider);
        while (await timer.WaitForNextTickAsync(stoppingToken))
            await RunOnceAsync(settings.BatchSize, stoppingToken);
    }

    private async Task RunOnceAsync(int batchSize, CancellationToken ct)
    {
        try
        {
            await (recorder ?? NullJobRunRecorder.Instance).RunRecordedAsync(
                JobName,
                timeProvider,
                token => PurgeAsync(batchSize, token),
                ct
            );
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex)
        {
            logger.LogError(ex, "DemoProspectSendRetentionJob iteration failed.");
        }
    }

    private async Task PurgeAsync(int batchSize, CancellationToken ct)
    {
        await using var scope = serviceProvider.CreateAsyncScope();
        var purger = scope.ServiceProvider.GetRequiredService<DemoProspectSendRetentionPurger>();
        var purged = await purger.PurgeAsync(timeProvider.GetUtcNow().UtcDateTime, batchSize, ct);
        if (purged > 0)
            logger.LogInformation("DemoProspectSendRetentionJob purged {PurgedCount} demo send record(s).", purged);
    }
}
