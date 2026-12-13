using BuildingBlocks.Jobs;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using TaxVision.PaymentClient.Domain.Webhooks;
using TaxVision.PaymentClient.Infrastructure.Persistence;

namespace TaxVision.PaymentClient.Infrastructure.Scheduling;

/// <summary>
/// F2-03 (CP-12, D-41): a los 90 días, el aviso del proveedor de la oficina ya resuelto pierde su cuerpo crudo
/// (datos del pagador) y su firma. La fila queda para el dedupe y el historial; los fallidos, rechazados y en
/// revisión conservan el cuerpo. Recorre todas las oficinas.
/// </summary>
public sealed class WebhookPayloadRetentionJob(
    IServiceScopeFactory scopeFactory,
    IDistributedLockFactory lockFactory,
    ILogger<WebhookPayloadRetentionJob> logger
) : PeriodicPaymentClientJob(scopeFactory, lockFactory, logger, TimeSpan.FromHours(6), TimeSpan.FromMinutes(30))
{
    public static readonly TimeSpan Retention = TimeSpan.FromDays(90);
    private const int BatchSize = 500;
    private const int MaxBatchesPerRun = 20;

    protected override string JobName => "webhook-payload-retention";

    protected override async Task RunOnceAsync(IServiceProvider services, CancellationToken ct)
    {
        var cutoff = DateTime.UtcNow - Retention;
        var total = 0;
        for (var batch = 0; batch < MaxBatchesPerRun; batch++)
        {
            using var scope = services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<PaymentClientDbContext>();
            var redacted = await RedactOldPayloadsAsync(db, cutoff, BatchSize, ct);
            total += redacted;
            if (redacted < BatchSize)
                break;
        }

        if (total > 0)
            logger.LogInformation("WebhookPayloadRetentionJob redacted {Count} webhook payload(s).", total);
    }

    /// <summary>Un lote por transacción (un SaveChanges); no publica mensajes.</summary>
    public static async Task<int> RedactOldPayloadsAsync(
        PaymentClientDbContext db,
        DateTime cutoffUtc,
        int batchSize,
        CancellationToken ct
    )
    {
        // Limpieza de plataforma: cruza oficinas a propósito.
        var events = await db
            .WebhookEvents.IgnoreQueryFilters()
            .Where(e =>
                e.ReceivedAtUtc < cutoffUtc
                && WebhookEvent.RedactableStatuses.Contains(e.Status)
                && e.RawPayload != WebhookEvent.RedactedPayload
            )
            .OrderBy(e => e.ReceivedAtUtc)
            .Take(batchSize)
            .ToListAsync(ct);

        var redacted = events.Count(e => e.RedactPayload().IsSuccess);
        if (redacted > 0)
            await db.SaveChangesAsync(ct);
        return redacted;
    }
}
