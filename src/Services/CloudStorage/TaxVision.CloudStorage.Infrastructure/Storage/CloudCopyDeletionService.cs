using BuildingBlocks.Platform.Ops;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using TaxVision.CloudStorage.Application.Abstractions;

namespace TaxVision.CloudStorage.Infrastructure.Storage;

/// <summary>CN-08: cada hora borra en Drive, OneDrive o Dropbox las copias de archivos borrados para siempre.</summary>
public sealed class CloudCopyDeletionService(
    IServiceScopeFactory scopeFactory,
    ILogger<CloudCopyDeletionService> logger,
    IJobRunRecorder? recorder = null,
    TimeProvider? clock = null
) : BackgroundService
{
    public const string JobName = "cloudstorage-cloud-copy-deletion";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromHours(1));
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
                async token =>
                {
                    await using var scope = scopeFactory.CreateAsyncScope();
                    var now = scope.ServiceProvider.GetRequiredService<ISystemClock>().UtcNow;
                    var deleted = await scope
                        .ServiceProvider.GetRequiredService<CloudCopyDeletionSweep>()
                        .RunOnceAsync(now, token);
                    if (deleted > 0)
                        logger.LogInformation("Deleted {Count} cloud copies of purged files.", deleted);
                },
                ct
            );
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception exception)
        {
            logger.LogError(exception, "CloudStorage cloud-copy deletion failed.");
        }
    }
}
