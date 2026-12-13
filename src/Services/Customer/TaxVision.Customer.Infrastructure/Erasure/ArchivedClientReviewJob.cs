using BuildingBlocks.Infrastructure.Hosting;
using BuildingBlocks.Platform.Ops;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using TaxVision.Customer.Application.Abstractions;
using TaxVision.Customer.Application.Privacy;

namespace TaxVision.Customer.Infrastructure.Erasure;

/// <summary>
/// PB-14 (D-95): revisión mensual de clientes archivados sin actividad. Pasa cada 6 horas; la constancia por oficina
/// y mes hace que cada oficina reciba un solo aviso al mes, aunque el servicio se reinicie. No borra nada.
/// </summary>
internal sealed class ArchivedClientReviewJob(
    IServiceScopeFactory scopeFactory,
    IHostApplicationLifetime lifetime,
    ILogger<ArchivedClientReviewJob> logger,
    IJobRunRecorder? recorder = null,
    TimeProvider? clock = null
) : BackgroundService
{
    /// <summary>Nombre del job en el registro de corridas (V2-F8-L02).</summary>
    public const string JobName = "customer-archived-client-review";

    private static readonly TimeSpan Interval = TimeSpan.FromHours(6);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await lifetime.WaitForApplicationStartedAsync(stoppingToken);

        while (!stoppingToken.IsCancellationRequested)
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
                return;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Archived client review failed; retrying on the next pass.");
            }

            try
            {
                await Task.Delay(Interval, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    private async Task RunOnceAsync(CancellationToken ct)
    {
        using var scope = scopeFactory.CreateScope();
        var notified = await ArchivedClientReviewSweep.RunAsync(
            scope.ServiceProvider,
            scope.ServiceProvider.GetRequiredService<ITransactionalUnitRunner>(),
            (clock ?? TimeProvider.System).GetUtcNow().UtcDateTime,
            logger,
            ct
        );
        if (notified > 0)
            logger.LogInformation("Archived client review notified {Offices} offices.", notified);
    }
}
