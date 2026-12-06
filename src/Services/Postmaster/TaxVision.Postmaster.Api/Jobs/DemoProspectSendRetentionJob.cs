using BuildingBlocks.Platform;
using BuildingBlocks.Platform.Ops;
using TaxVision.Postmaster.Infrastructure.Persistence;
using TaxVision.Postmaster.Infrastructure.Retention;

namespace TaxVision.Postmaster.Api.Jobs;

/// <summary>
/// NR-17: cada hora borra los envíos vencidos de la demo pública (72 h el código, 24 meses el resto). Sin candado:
/// borrar lo vencido dos veces no cambia nada.
/// </summary>
public sealed class DemoProspectSendRetentionJob(
    IServiceScopeFactory scopeFactory,
    ILogger<DemoProspectSendRetentionJob> logger,
    IJobRunRecorder? recorder = null,
    TimeProvider? clock = null
) : BackgroundService
{
    /// <summary>Nombre del job en el registro de corridas (V2-F8-L02).</summary>
    public const string JobName = "postmaster-demo-prospect-retention";

    private const int BatchSize = 500;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(DemoProspectRetention.SweepInterval);
        do
        {
            await (recorder ?? NullJobRunRecorder.Instance).RunRecordedAsync(
                JobName,
                clock ?? TimeProvider.System,
                RunOnceAsync,
                stoppingToken
            );
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    private async Task RunOnceAsync(CancellationToken ct)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var purger = new DemoProspectSendRetentionPurger(
            scope.ServiceProvider.GetRequiredService<PostmasterDbContext>()
        );
        var purged = await purger.PurgeAsync((clock ?? TimeProvider.System).GetUtcNow().UtcDateTime, BatchSize, ct);

        if (purged > 0)
            logger.LogInformation("Removed {Count} demo send(s) past their retention term.", purged);
    }
}
