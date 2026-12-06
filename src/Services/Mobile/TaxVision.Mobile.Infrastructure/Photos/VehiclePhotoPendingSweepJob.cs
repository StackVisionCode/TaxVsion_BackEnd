using BuildingBlocks.Infrastructure.Hosting;
using BuildingBlocks.Platform.Ops;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using TaxVision.Mobile.Infrastructure.Scheduling;

namespace TaxVision.Mobile.Infrastructure.Photos;

/// <summary>
/// Corre <see cref="VehiclePhotoPendingSweeper"/> cada 5 minutos dentro de mobile-api, con el lock de Redis que
/// usa la purga GPS: una sola réplica a la vez. Sin lock esa pasada no barre y se reintenta en la siguiente.
/// </summary>
internal sealed class VehiclePhotoPendingSweepJob(
    IServiceScopeFactory scopes,
    IDistributedLockFactory locks,
    IHostApplicationLifetime lifetime,
    TimeProvider clock,
    ILogger<VehiclePhotoPendingSweepJob> logger,
    IJobRunRecorder? recorder = null
) : BackgroundService
{
    /// <summary>Nombre del job en el registro de corridas (V2-F8-L02).</summary>
    public const string JobName = "mobile-vehicle-photo-pending-sweep";

    private const string LockKey = "job:vehicle-photo-pending-sweep";
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(5);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await lifetime.WaitForApplicationStartedAsync(stoppingToken);
        while (!stoppingToken.IsCancellationRequested)
        {
            await RunOnceSafeAsync(stoppingToken);
            try
            {
                await Task.Delay(Interval, clock, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    internal async Task RunOnceSafeAsync(CancellationToken ct)
    {
        try
        {
            await (recorder ?? NullJobRunRecorder.Instance).RunRecordedAsync(JobName, clock, SweepAsync, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex)
        {
            logger.LogError(ex, "Vehicle photo pending sweep failed; the next pass retries.");
        }
    }

    private async Task SweepAsync(CancellationToken ct)
    {
        await using var handle = await locks.TryAcquireAsync(LockKey, TimeSpan.FromMinutes(4), ct);
        if (handle is null)
            return;
        await using var scope = scopes.CreateAsyncScope();
        var sweeper = scope.ServiceProvider.GetRequiredService<VehiclePhotoPendingSweeper>();
        var discarded = await sweeper.SweepOnceAsync(ct);
        if (discarded > 0)
            logger.LogInformation("Discarded {Count} expired pending vehicle photos.", discarded);
    }
}
