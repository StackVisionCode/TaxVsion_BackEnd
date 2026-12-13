using BuildingBlocks.Common;
using BuildingBlocks.Infrastructure.Hosting;
using BuildingBlocks.Jobs;
using BuildingBlocks.Messaging;
using BuildingBlocks.Platform.Ops;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TaxVision.Tenant.Application.Profiles.Abstractions;
using TaxVision.Tenant.Application.Purge;
using TaxVision.Tenant.Application.Tenants.Abstractions;
using TaxVision.Tenant.Application.Tenants.Retention;
using TaxVision.Tenant.Infrastructure.Persistence;
using TaxVision.Tenant.Infrastructure.Scheduling;

namespace TaxVision.Tenant.Infrastructure.Retention;

/// <summary>
/// V2-F5-L09/L10: job de retención de oficinas cerradas. Con <c>Tenant:Purge:Enabled</c> apagado no hace nada. Encendido,
/// recorre por lotes las oficinas cerradas cerca de su purga y, una por unidad, publica el aviso o la solicitud de
/// purga (que abre la saga); después reintenta las corridas con servicios sin acuse. Nunca borra.
/// <para>
/// Varias réplicas: el lock de Redis deja una pasada a la vez; si dos llegaran a la misma oficina, el token de versión
/// hace que la segunda choque y la salte sin publicar.
/// </para>
/// </summary>
internal sealed class TenantRetentionJob(
    IServiceScopeFactory scopeFactory,
    IDistributedLockFactory locks,
    IOptions<TenantRetentionOptions> options,
    IOptions<TenantPurgeOptions> purgeOptions,
    ILogger<TenantRetentionJob> logger,
    IJobRunRecorder? recorder = null,
    TimeProvider? clock = null
) : BackgroundService
{
    /// <summary>Nombre del job en el registro de corridas (V2-F8-L02).</summary>
    public const string JobName = "tenant-retention";

    private const string LockKey = "job:tenant-retention";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Wolverine aún no arrancó cuando arrancan los hosted services: sin la espera la primera pasada se pierde.
        using (var scope = scopeFactory.CreateScope())
            await scope
                .ServiceProvider.GetRequiredService<IHostApplicationLifetime>()
                .WaitForApplicationStartedAsync(stoppingToken);

        var settings = options.Value;
        if (!settings.Enabled)
            return;

        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(settings.IntervalMinutes));
        do
        {
            try
            {
                await (recorder ?? NullJobRunRecorder.Instance).RunRecordedAsync(
                    JobName,
                    clock ?? TimeProvider.System,
                    token => RunGuardedAsync(settings, token),
                    stoppingToken
                );
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "TenantRetentionJob failed; retrying on the next tick.");
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    private async Task RunGuardedAsync(TenantRetentionOptions settings, CancellationToken ct)
    {
        if (!purgeOptions.Value.Enabled)
            return;

        await using var handle = await locks.TryAcquireAsync(
            LockKey,
            TimeSpan.FromMinutes(settings.LockTtlMinutes),
            ct
        );
        if (handle is null)
        {
            logger.LogDebug("TenantRetentionJob skipped this tick: another replica holds the lock.");
            return;
        }

        var sent = await SweepAsync(settings.BatchSize, DateTime.UtcNow, ct);
        if (sent > 0)
            logger.LogInformation("TenantRetentionJob published {Sent} retention message(s).", sent);
    }

    /// <summary>Una pasada completa; devuelve cuántos mensajes salieron. Con la purga apagada, ninguno.</summary>
    internal async Task<int> SweepAsync(int batchSize, DateTime nowUtc, CancellationToken ct)
    {
        var purge = purgeOptions.Value;
        if (!purge.Enabled)
            return 0;

        // El job es el origen de la traza: un id por pasada.
        var correlationId = Guid.NewGuid().ToString("N");
        var sent = await SweepTenantsAsync(batchSize, nowUtc, correlationId, ct);
        sent += await SweepRetriesAsync(batchSize, nowUtc, purge, correlationId, ct);
        return sent;
    }

    private async Task<int> SweepTenantsAsync(
        int batchSize,
        DateTime nowUtc,
        string correlationId,
        CancellationToken ct
    )
    {
        var horizon = TenantRetention.NoticeHorizon(nowUtc);
        Guid? after = null;
        var sent = 0;
        while (!ct.IsCancellationRequested)
        {
            IReadOnlyList<Guid> page;
            using (var scope = scopeFactory.CreateScope())
                page = await scope
                    .ServiceProvider.GetRequiredService<ITenantRetentionCandidates>()
                    .ListDueAsync(horizon, after, batchSize, ct);

            foreach (var tenantId in page)
            {
                var committed = await RunUnitAsync(
                    tenantId,
                    correlationId,
                    (services, token) =>
                        TenantRetention.AdvanceAsync(
                            tenantId,
                            nowUtc,
                            correlationId,
                            services.GetRequiredService<ITenantRepository>(),
                            services.GetRequiredService<ITenantPurgeRunRepository>(),
                            services.GetRequiredService<IOfficeProfileRepository>(),
                            token
                        ),
                    ct
                );
                if (committed)
                    sent++;
            }

            if (page.Count < batchSize)
                break;
            after = page[^1];
        }
        return sent;
    }

    private async Task<int> SweepRetriesAsync(
        int batchSize,
        DateTime nowUtc,
        TenantPurgeOptions purge,
        string correlationId,
        CancellationToken ct
    )
    {
        var lastRequestedBefore = nowUtc - purge.RetryAfter;
        Guid? after = null;
        var sent = 0;
        while (!ct.IsCancellationRequested)
        {
            IReadOnlyList<Guid> page;
            using (var scope = scopeFactory.CreateScope())
                page = await scope
                    .ServiceProvider.GetRequiredService<ITenantPurgeRunRepository>()
                    .ListRetryDueAsync(lastRequestedBefore, after, batchSize, ct);

            foreach (var runId in page)
            {
                var committed = await RunUnitAsync(
                    runId,
                    correlationId,
                    async (services, token) =>
                        await TenantPurgeRetries.RetryIfDueAsync(
                            runId,
                            nowUtc,
                            purge,
                            correlationId,
                            services.GetRequiredService<ITenantPurgeRunRepository>(),
                            token
                        ),
                    ct,
                    saveWithoutMessage: true
                );
                if (committed)
                    sent++;
            }

            if (page.Count < batchSize)
                break;
            after = page[^1];
        }
        return sent;
    }

    // Una unidad por oficina o corrida: una colisión o un fallo no arrastra a las demás. Devuelve si salió un mensaje.
    private async Task<bool> RunUnitAsync(
        Guid id,
        string correlationId,
        Func<IServiceProvider, CancellationToken, Task<IntegrationEvent?>> work,
        CancellationToken ct,
        bool saveWithoutMessage = false
    )
    {
        var published = false;
        var result = await TransactionalJobUnit.RunAsync<TenantDbContext>(
            scopeFactory,
            async (unit, token) =>
            {
                using var correlationScope = unit
                    .Services.GetRequiredService<ICorrelationContext>()
                    .Push(correlationId);
                var message = await work(unit.Services, token);
                if (message is null)
                    // Por si acaso: una corrida con cambios se guarda aunque no publique nada.
                    return saveWithoutMessage && unit.DbContext.ChangeTracker.HasChanges();

                await unit.PublishAsync(message);
                published = true;
                return true;
            },
            logger,
            ct
        );

        if (result.Outcome == JobUnitOutcome.Failed)
            logger.LogError(result.Exception, "TenantRetentionJob failed for {Id}.", id);

        return published && result.Outcome == JobUnitOutcome.Committed;
    }
}
