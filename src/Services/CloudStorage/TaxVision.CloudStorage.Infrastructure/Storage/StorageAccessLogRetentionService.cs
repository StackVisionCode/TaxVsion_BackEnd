using BuildingBlocks.Platform.Ops;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using TaxVision.CloudStorage.Application.Abstractions;

namespace TaxVision.CloudStorage.Infrastructure.Storage;

/// <summary>F2-03 (CP-17, D-41): borra los accesos a archivos (IP y navegador) de más de 12 meses, por lotes.</summary>
public sealed class StorageAccessLogRetentionService(
    IServiceScopeFactory scopeFactory,
    ILogger<StorageAccessLogRetentionService> logger,
    IJobRunRecorder? recorder = null,
    TimeProvider? clock = null
) : BackgroundService
{
    public const string JobName = "cloudstorage-access-log-retention";
    public static readonly TimeSpan Retention = TimeSpan.FromDays(365);
    private const int BatchSize = 1000;
    private const int MaxBatchesPerRun = 50;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await RunAsync(stoppingToken);
        using var timer = new PeriodicTimer(TimeSpan.FromHours(6));
        while (await timer.WaitForNextTickAsync(stoppingToken))
            await RunAsync(stoppingToken);
    }

    private async Task RunAsync(CancellationToken ct)
    {
        try
        {
            await (recorder ?? NullJobRunRecorder.Instance).RunRecordedAsync(
                JobName,
                clock ?? TimeProvider.System,
                PurgeOnceAsync,
                ct
            );
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception exception)
        {
            logger.LogError(exception, "CloudStorage access log retention failed.");
        }
    }

    private async Task PurgeOnceAsync(CancellationToken ct)
    {
        var cutoff = (clock ?? TimeProvider.System).GetUtcNow().UtcDateTime - Retention;
        var total = 0;
        // Un lote por sentencia: cada DELETE es su propia transacción.
        for (var batch = 0; batch < MaxBatchesPerRun; batch++)
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var audit = scope.ServiceProvider.GetRequiredService<IStorageAuditRepository>();
            var deleted = await audit.PurgeOlderThanAsync(cutoff, BatchSize, ct);
            total += deleted;
            if (deleted < BatchSize)
                break;
        }

        if (total > 0)
            logger.LogInformation("Purged {Count} CloudStorage access logs older than {Cutoff:o}.", total, cutoff);
    }
}
