using BuildingBlocks.Infrastructure.Hosting;
using BuildingBlocks.Platform.Ops;
using BuildingBlocks.Quotas;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using TaxVision.Signature.Application.Abstractions;
using TaxVision.Signature.Application.Quota;
using TaxVision.Signature.Application.Requests.Commands.Send;
using Wolverine;

namespace TaxVision.Signature.Infrastructure.Scheduling;

/// <summary>
/// F3 — Scheduled Send. Cada minuto barre las solicitudes <c>Scheduled</c> cuyo
/// <c>ScheduledSendAtUtc</c> ya llegó e invoca el mismo <see cref="SendSignatureRequestCommand"/>
/// que usa el envío manual: así se centraliza la emisión del evento de envío, la rotación de
/// tokens, el guardado y la invalidación de caché. Idempotente: si el envío ya ocurrió
/// (concurrencia con un envío manual), <c>Send</c> del dominio devuelve <c>NotEditable</c> y el
/// scheduler lo registra sin levantar error. Scan cross-tenant.
/// <para>
/// Mantenimiento de la cuota de solicitudes de firma en cada pasada: libera las reservas de programados vencidas
/// (fecha + margen sin envío) y, una vez por día UTC, republica el uso de las oficinas con contador vivo.
/// </para>
/// </summary>
public sealed class ScheduledSendScheduler(
    IServiceProvider serviceProvider,
    ILogger<ScheduledSendScheduler> logger,
    IJobRunRecorder? recorder = null,
    TimeProvider? clock = null
) : BackgroundService
{
    /// <summary>Nombre del job en el registro de corridas (V2-F8-L02).</summary>
    public const string JobName = "signature-scheduled-send";

    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan UsageLookback = TimeSpan.FromDays(35);
    private const int BatchSize = 50;

    private DateOnly? _lastRepublishDay;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var lifetime = serviceProvider.GetRequiredService<IHostApplicationLifetime>();
        await lifetime.WaitForApplicationStartedAsync(stoppingToken);

        while (!stoppingToken.IsCancellationRequested)
        {
            await RunOnceSafeAsync(stoppingToken);
            try
            {
                await Task.Delay(Interval, stoppingToken);
            }
            catch (TaskCanceledException)
            {
                break;
            }
        }
    }

    private async Task RunOnceSafeAsync(CancellationToken ct)
    {
        try
        {
            await (recorder ?? NullJobRunRecorder.Instance).RunRecordedAsync(
                JobName,
                clock ?? TimeProvider.System,
                async token =>
                {
                    await RunOnceAsync(token);
                    await ExpireQuotaReservationsAsync(token);
                    await RepublishQuotaUsageAsync(DateTime.UtcNow, token);
                },
                ct
            );
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "ScheduledSendScheduler iteration failed.");
        }
    }

    /// <summary>Libera las reservas vencidas (cada una en su transacción) y republica el uso de cada oficina afectada.</summary>
    internal async Task ExpireQuotaReservationsAsync(CancellationToken ct)
    {
        using var scope = serviceProvider.CreateScope();
        var now = DateTime.UtcNow;
        var tenants = await scope
            .ServiceProvider.GetRequiredService<ISignatureQuotaUsageReader>()
            .ListTenantsWithExpiredReservationsAsync(now, ct);
        if (tenants.Count == 0)
            return;

        var expired = await scope.ServiceProvider.GetRequiredService<IQuotaLedger>().ExpireAsync(now, BatchSize, ct);
        await RepublishAsync(scope.ServiceProvider.GetRequiredService<IMessageBus>(), tenants, ct);
        logger.LogInformation("ScheduledSendScheduler released {Count} expired signature quota reservations.", expired);
    }

    /// <summary>Una vez por día UTC: el uso de cada oficina con contador vivo, para corregir eventos perdidos.</summary>
    internal async Task RepublishQuotaUsageAsync(DateTime nowUtc, CancellationToken ct)
    {
        var today = DateOnly.FromDateTime(nowUtc);
        if (_lastRepublishDay == today)
            return;

        using var scope = serviceProvider.CreateScope();
        var tenants = await scope
            .ServiceProvider.GetRequiredService<ISignatureQuotaUsageReader>()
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
                await bus.InvokeAsync(new PublishSignatureUsageSummaryCommand(tenantId), ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Signature quota usage republish for tenant {TenantId} failed.", tenantId);
            }
        }
    }

    private async Task RunOnceAsync(CancellationToken ct)
    {
        using var scope = serviceProvider.CreateScope();
        var repository = scope.ServiceProvider.GetRequiredService<ISignatureRequestRepository>();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        var now = DateTime.UtcNow;
        var candidates = await repository.ListScheduledReadyToSendAsync(now, BatchSize, ct);
        if (candidates.Count == 0)
            return;

        var sent = 0;
        foreach (var request in candidates)
        {
            // El handler re-lee el aggregate dentro de su propio scope: necesitamos invocar por bus
            // para que la auditoría, los eventos y la cadena de persistencia funcionen igual que un envío
            // manual (guardrail: no duplicar pipelines).
            var cmd = new SendSignatureRequestCommand(request.TenantId, request.Id);
            try
            {
                await bus.InvokeAsync(cmd, ct);
                sent++;
            }
            catch (Exception ex)
            {
                logger.LogWarning(
                    ex,
                    "ScheduledSendScheduler could not send scheduled request {RequestId}; will retry on next tick.",
                    request.Id
                );
            }
        }

        if (sent > 0)
            logger.LogInformation("ScheduledSendScheduler dispatched {Count} scheduled requests.", sent);
    }
}
