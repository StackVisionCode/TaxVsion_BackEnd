using BuildingBlocks.Persistence;
using BuildingBlocks.Platform.Ops;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using TaxVision.CloudStorage.Domain.Files;
using TaxVision.CloudStorage.Infrastructure.Persistence;

namespace TaxVision.CloudStorage.Infrastructure.Storage;

/// <summary>
/// F2-03 (CP-22): una vez al día manda a la papelera, ya vencidos, los archivos infectados sin legal hold de más de
/// 30 días. La purga de la papelera los borra de la cuarentena con todas sus versiones y deja su rastro.
/// </summary>
public sealed class InfectedQuarantineRetirementService(
    IServiceScopeFactory scopeFactory,
    ILogger<InfectedQuarantineRetirementService> logger,
    IJobRunRecorder? recorder = null,
    TimeProvider? clock = null
) : BackgroundService
{
    public const string JobName = "cloudstorage-infected-quarantine-retirement";
    private const int BatchSize = 200;
    private const int MaxBatchesPerRun = 25;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await RunAsync(stoppingToken);
        using var timer = new PeriodicTimer(TimeSpan.FromHours(24));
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
                RetireOnceAsync,
                ct
            );
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception exception)
        {
            logger.LogError(exception, "Infected quarantine retirement failed.");
        }
    }

    private async Task RetireOnceAsync(CancellationToken ct)
    {
        var now = (clock ?? TimeProvider.System).GetUtcNow().UtcDateTime;
        var cutoff = now - FileObject.InfectedRetention;
        var total = 0;
        // Un lote por transacción: cada SaveChanges deja su parte hecha aunque el siguiente falle.
        for (var batch = 0; batch < MaxBatchesPerRun; batch++)
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<CloudStorageDbContext>();
            var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var files = await db
                .Files.IgnoreQueryFilters()
                .Where(f => f.Status == FileStatus.Infected && !f.IsLegalHeld && f.ScannedAtUtc < cutoff)
                .OrderBy(f => f.ScannedAtUtc)
                .Take(BatchSize)
                .ToListAsync(ct);
            var retired = files.Count(file => file.RetireInfected(now).IsSuccess);
            if (retired > 0)
                await unitOfWork.SaveChangesAsync(ct);
            total += retired;
            if (files.Count < BatchSize)
                break;
        }

        if (total > 0)
            logger.LogInformation("Sent {Count} infected files older than 30 days to be purged.", total);
    }
}
