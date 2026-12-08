using BuildingBlocks.Infrastructure.Hosting;
using BuildingBlocks.Platform.Ops;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using TaxVision.CloudStorage.Application.Files.Commands;
using TaxVision.CloudStorage.Application.Quotas;
using Wolverine;
using Wolverine.Runtime;

namespace TaxVision.CloudStorage.Infrastructure.Storage;

/// <summary>
/// Cada <see cref="Interval"/> busca archivos en espera que ya caben (se liberó o compró espacio, o la oficina se
/// reactivó) y los termina de guardar. Antes suelta las reservas vencidas; después borra las grabaciones vencidas y revisa los avisos a la oficina.
/// Dos réplicas a la vez no duplican: el id del archivo es único y las marcas de aviso chocan.
/// </summary>
public sealed class HeldFileReleaseService(
    IServiceScopeFactory scopeFactory,
    IWolverineRuntime runtime,
    IHostApplicationLifetime lifetime,
    ILogger<HeldFileReleaseService> logger,
    IJobRunRecorder? recorder = null,
    TimeProvider? clock = null
) : BackgroundService
{
    public const string JobName = "cloudstorage-held-file-release";

    private const int BatchSize = 100;
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(2);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Sin esperar el arranque, invocar puede ganarle a Wolverine (WolverineHasNotStartedException).
        await lifetime.WaitForApplicationStartedAsync(stoppingToken);

        using var timer = new PeriodicTimer(Interval);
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
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Held file release iteration failed.");
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    private async Task RunOnceAsync(CancellationToken ct)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var heldFiles = scope.ServiceProvider.GetRequiredService<IHeldFileRepository>();
        var reservations = scope.ServiceProvider.GetRequiredService<IStorageReservationRepository>();
        var now = (clock ?? TimeProvider.System).GetUtcNow().UtcDateTime;

        foreach (var expired in await reservations.ListExpiredAsync(now, BatchSize, ct))
            await InvokeAsync(new ExpireStorageReservationCommand(expired.TenantId, expired.ReservationId), ct);
        // En este orden: lo que ya cabe se guarda antes de borrar o avisar nada.
        foreach (var held in await heldFiles.ListReleasableAsync(BatchSize, ct))
            await InvokeAsync(new ReleaseHeldFileCommand(held.TenantId, held.FileId), ct);
        foreach (var held in await heldFiles.ListExpiredAsync(now, BatchSize, ct))
            await InvokeAsync(new ExpireHeldFileCommand(held.TenantId, held.FileId), ct);
        foreach (var tenantId in await heldFiles.ListTenantsWithAlertsAsync(now, ct))
            await InvokeAsync(new ReviewStorageAlertsCommand(tenantId), ct);
    }

    // Bus propio (no del scope): cada handler va en su transacción y vuelve a comprobar el estado.
    private async Task InvokeAsync(object command, CancellationToken ct)
    {
        try
        {
            await new MessageBus(runtime).InvokeAsync(command, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "{Command} failed; it will be retried.", command);
        }
    }
}
