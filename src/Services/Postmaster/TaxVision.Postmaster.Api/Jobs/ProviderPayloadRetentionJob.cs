using BuildingBlocks.Platform.Ops;
using TaxVision.Postmaster.Infrastructure.Persistence;
using TaxVision.Postmaster.Infrastructure.Retention;

namespace TaxVision.Postmaster.Api.Jobs;

/// <summary>
/// F2-03 (CA-10, CA-14, D-41): cada 6 h vacía el cuerpo crudo de los avisos del proveedor de más de 90 días. Sin
/// candado: vaciar dos veces lo mismo no cambia nada.
/// </summary>
public sealed class ProviderPayloadRetentionJob(
    IServiceScopeFactory scopeFactory,
    ILogger<ProviderPayloadRetentionJob> logger,
    IJobRunRecorder? recorder = null,
    TimeProvider? clock = null
) : BackgroundService
{
    public const string JobName = "postmaster-provider-payload-retention";

    private const int BatchSize = 500;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromHours(6));
        do
        {
            try
            {
                await (recorder ?? NullJobRunRecorder.Instance).RunRecordedAsync(
                    JobName,
                    clock ?? TimeProvider.System,
                    RunOnceAsync,
                    stoppingToken
                );
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Provider payload retention failed.");
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    private async Task RunOnceAsync(CancellationToken ct)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var purger = new SentMessageEventPayloadRetentionPurger(
            scope.ServiceProvider.GetRequiredService<PostmasterDbContext>()
        );
        var now = (clock ?? TimeProvider.System).GetUtcNow().UtcDateTime;
        var cleared = await purger.ClearAsync(now - SentMessageEventPayloadRetentionPurger.Retention, BatchSize, ct);

        if (cleared > 0)
            logger.LogInformation("Cleared the raw provider payload of {Count} delivery event(s).", cleared);
    }
}
