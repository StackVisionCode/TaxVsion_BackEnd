using BuildingBlocks.Platform.Ops;
using BuildingBlocks.Quotas;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TaxVision.Campaigns.Application.FreeChannels.Abstractions;
using TaxVision.Campaigns.Application.FreeChannels.Commands;
using TaxVision.Campaigns.Application.Runs.Abstractions;
using TaxVision.Campaigns.Application.Runs.Commands;
using Wolverine;

namespace TaxVision.Campaigns.Infrastructure.Jobs;

/// <summary>Opciones del barrido de runs que no cierran (<c>Campaigns:RunSweep</c>).</summary>
public sealed class CampaignRunSweepOptions
{
    public const string SectionName = "Campaigns:RunSweep";

    /// <summary>Encendido en appsettings.json desde 2026-11-07. Lo que esté en la DLQ de resultados se marca Unknown.</summary>
    public bool Enabled { get; set; }

    /// <summary>Edad a partir de la cual un run en Dispatching se cierra por tiempo (por encima del DLR típico de SMS).</summary>
    public double StaleAfterHours { get; set; } = 48;

    public TimeSpan Interval { get; set; } = TimeSpan.FromMinutes(15);

    public int BatchSize { get; set; } = 100;

    /// <summary>Retoma los runs que quedaron en Created. Independiente de <see cref="Enabled"/>: no depende de la DLQ.</summary>
    public bool ResumeCreatedEnabled { get; set; } = true;

    /// <summary>Edad a partir de la cual un run en Created ya no tiene un envío en curso.</summary>
    public TimeSpan ResumeCreatedAfter { get; set; } = TimeSpan.FromMinutes(15);
}

/// <summary>
/// Barrido de runs que no cierran (CMP-03): por cada run viejo en <c>Dispatching</c> invoca
/// <see cref="SweepStaleCampaignRunCommand"/>, que corre con la transacción y el outbox de su handler. El job
/// no guarda ni publica por su cuenta. Sin candado de líder: la RowVersion del run hace no-op al segundo.
/// PB2: además libera las reservas de cuota vencidas y republica una vez al día el uso de Push e In-App.
/// </summary>
public sealed class CampaignRunSweepJob(
    IServiceProvider services,
    IOptionsMonitor<CampaignRunSweepOptions> options,
    ILogger<CampaignRunSweepJob> logger,
    IJobRunRecorder? recorder = null,
    TimeProvider? clock = null
) : BackgroundService
{
    /// <summary>Nombres en el registro de corridas (V2-F8-L02): el barrido de runs y el mantenimiento de cuota.</summary>
    public const string JobName = "campaign-run-sweep";
    public const string QuotaMaintenanceJobName = "campaign-free-channel-quota-maintenance";

    // Contadores tocados en este plazo cuentan como vivos (un mes de suscripción y margen).
    private static readonly TimeSpan UsageLookback = TimeSpan.FromDays(35);

    private DateOnly? _lastRepublishDay;

    private IJobRunRecorder Recorder => recorder ?? NullJobRunRecorder.Instance;
    private TimeProvider Clock => clock ?? TimeProvider.System;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var current = options.CurrentValue;
            if (current.Enabled || current.ResumeCreatedEnabled)
            {
                try
                {
                    await Recorder.RunRecordedAsync(
                        JobName,
                        Clock,
                        async token =>
                        {
                            if (current.ResumeCreatedEnabled)
                                await ResumeCreatedAsync(current, token);
                            if (current.Enabled)
                                await SweepAsync(current, token);
                        },
                        stoppingToken
                    );
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    logger.LogError(ex, "Campaign run sweep failed; will retry next interval.");
                }
            }

            try
            {
                await Recorder.RunRecordedAsync(
                    QuotaMaintenanceJobName,
                    Clock,
                    async token =>
                    {
                        await ExpireFreeChannelReservationsAsync(current.BatchSize, token);
                        await RepublishFreeChannelUsageAsync(DateTime.UtcNow, token);
                    },
                    stoppingToken
                );
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Free channel quota maintenance failed; will retry next interval.");
            }

            try
            {
                await Task.Delay(current.Interval, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    /// <summary>CMP-05: una unidad por run, con la misma referencia en el Wallet. Un run que falla no corta el lote.</summary>
    public async Task ResumeCreatedAsync(CampaignRunSweepOptions current, CancellationToken ct)
    {
        using var scope = services.CreateScope();
        var runs = scope.ServiceProvider.GetRequiredService<ICampaignRunRepository>();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        var created = await runs.ListCreatedBeforeAsync(
            DateTime.UtcNow - current.ResumeCreatedAfter,
            current.BatchSize,
            ct
        );
        foreach (var run in created)
        {
            try
            {
                await bus.InvokeAsync(new ResumeCreatedCampaignRunCommand(run.TenantId, run.Id), ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Resume of campaign run {RunId} failed; next interval retries.", run.Id);
            }
        }
    }

    /// <summary>
    /// CMP-014: libera las reservas de cuota sin cierre ya vencidas (run atascado). El libro suelta cada una en su
    /// transacción; después, el uso de cada oficina afectada sale de nuevo por el outbox de su handler.
    /// </summary>
    public async Task ExpireFreeChannelReservationsAsync(int batchSize, CancellationToken ct)
    {
        using var scope = services.CreateScope();
        var now = DateTime.UtcNow;
        var tenants = await scope
            .ServiceProvider.GetRequiredService<IFreeChannelQuotaUsageReader>()
            .ListTenantsWithExpiredReservationsAsync(now, ct);
        if (tenants.Count == 0)
            return;

        var expired = await scope.ServiceProvider.GetRequiredService<IQuotaLedger>().ExpireAsync(now, batchSize, ct);
        await RepublishAsync(scope.ServiceProvider.GetRequiredService<IMessageBus>(), tenants, ct);
        logger.LogInformation("Campaign quota sweep released {Count} stale reservations.", expired);
    }

    /// <summary>Una vez por día UTC: el uso de cada oficina con contador vivo, para corregir eventos perdidos.</summary>
    public async Task RepublishFreeChannelUsageAsync(DateTime nowUtc, CancellationToken ct)
    {
        var today = DateOnly.FromDateTime(nowUtc);
        if (_lastRepublishDay == today)
            return;

        using var scope = services.CreateScope();
        var tenants = await scope
            .ServiceProvider.GetRequiredService<IFreeChannelQuotaUsageReader>()
            .ListTenantsWithUsageSinceAsync(nowUtc - UsageLookback, ct);
        await RepublishAsync(scope.ServiceProvider.GetRequiredService<IMessageBus>(), tenants, ct);
        _lastRepublishDay = today;
    }

    // Una oficina por invocación (su transacción y su outbox); una que falla no corta el lote.
    private async Task RepublishAsync(IMessageBus bus, IReadOnlyList<Guid> tenants, CancellationToken ct)
    {
        foreach (var tenantId in tenants)
        {
            try
            {
                await bus.InvokeAsync(new RepublishFreeChannelUsageCommand(tenantId), ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Free channel usage republish for tenant {TenantId} failed.", tenantId);
            }
        }
    }

    private async Task SweepAsync(CampaignRunSweepOptions current, CancellationToken ct)
    {
        using var scope = services.CreateScope();
        var runs = scope.ServiceProvider.GetRequiredService<ICampaignRunRepository>();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        var createdBefore = DateTime.UtcNow.AddHours(-current.StaleAfterHours);
        var stale = await runs.ListStaleDispatchingAsync(createdBefore, current.BatchSize, ct);
        foreach (var run in stale)
        {
            // Un run que falla no corta el lote.
            try
            {
                await bus.InvokeAsync(new SweepStaleCampaignRunCommand(run.TenantId, run.Id), ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Sweep of campaign run {RunId} failed; next interval retries.", run.Id);
            }
        }

        if (stale.Count > 0)
            logger.LogInformation("Campaign run sweep processed {Count} stale runs.", stale.Count);
    }
}
