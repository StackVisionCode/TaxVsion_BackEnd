using BuildingBlocks.Common;
using BuildingBlocks.Messaging;
using BuildingBlocks.Messaging.CloudStorageIntegrationEvents;
using BuildingBlocks.Persistence;
using TaxVision.CloudStorage.Application.Abstractions;
using TaxVision.CloudStorage.Domain.Quotas;
using Wolverine;

namespace TaxVision.CloudStorage.Application.Quotas;

/// <summary>
/// Revisa los avisos de una oficina: nivel de uso, archivos en espera, los que ya se guardaron y las grabaciones por
/// borrarse. Lo despacha HeldFileReleaseService después de intentar guardar lo pendiente.
/// </summary>
public sealed record ReviewStorageAlertsCommand(Guid TenantId);

public static class ReviewStorageAlertsHandler
{
    public static async Task Handle(
        ReviewStorageAlertsCommand command,
        IStorageLimitRepository limits,
        IHeldFileRepository heldFiles,
        ISystemClock clock,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        ICorrelationContext correlation,
        CancellationToken ct
    )
    {
        var limit = await limits.GetAsync(command.TenantId, ct);
        if (limit is null)
            return;

        var now = clock.UtcNow;
        var alerts = new List<IntegrationEvent>();

        if (limit.ReviewUsageLevel() is { } level)
            alerts.Add(
                new StorageUsageLevelReachedIntegrationEvent
                {
                    TenantId = limit.TenantId,
                    LevelPercent = level,
                    UsedBytes = limit.UsedBytes,
                    ReservedBytes = limit.ReservedBytes,
                    MaxBytes = limit.MaxBytes,
                    CorrelationId = correlation.CorrelationId,
                }
            );

        var waiting = await heldFiles.SummarizeAsync(limit.TenantId, ct);
        if (waiting.Total == 0 && limit.HeldFilesNotifiedAtUtc is not null)
        {
            // Si todo lo avisado se borró en vez de guardarse, no hay buena noticia que dar.
            var saved = limit.CloseHeldFilesNotice();
            if (saved > 0)
                alerts.Add(
                    new HeldFilesSavedIntegrationEvent
                    {
                        TenantId = limit.TenantId,
                        FileCount = saved,
                        CorrelationId = correlation.CorrelationId,
                    }
                );
        }
        else if (waiting.Total > 0 && limit.CanAnnounceHeldFiles(now))
        {
            var unannounced = await heldFiles.ListUnannouncedAsync(limit.TenantId, ct);
            if (unannounced.Count > 0)
            {
                foreach (var held in unannounced)
                    held.MarkNotified(now);
                limit.MarkHeldFilesAnnounced(now);
                alerts.Add(
                    new HeldFilesWaitingIntegrationEvent
                    {
                        TenantId = limit.TenantId,
                        SignatureCount = waiting.Signatures,
                        DocumentCount = waiting.Documents,
                        RecordingCount = waiting.Recordings,
                        WaitingBytes = waiting.TotalBytes,
                        WaitingSinceUtc = waiting.OldestHeldAtUtc ?? now,
                        UsedBytes = limit.UsedBytes,
                        ReservedBytes = limit.ReservedBytes,
                        MaxBytes = limit.MaxBytes,
                        CorrelationId = correlation.CorrelationId,
                    }
                );
            }
        }

        var expiring = await heldFiles.ListExpiringAsync(limit.TenantId, now + HeldFile.ExpiryWarning, ct);
        if (expiring.Count > 0)
        {
            foreach (var held in expiring)
                held.MarkExpiryNotified(now);
            alerts.Add(
                new HeldRecordingsExpiringIntegrationEvent
                {
                    TenantId = limit.TenantId,
                    FileCount = expiring.Count,
                    DeletesAtUtc = expiring.Min(held => held.DeletesAtUtc(now)!.Value),
                    CorrelationId = correlation.CorrelationId,
                }
            );
        }

        await unitOfWork.SaveChangesAsync(ct);
        foreach (var alert in alerts)
            await bus.PublishAsync((object)alert);
    }
}
