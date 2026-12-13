using BuildingBlocks.Common;
using BuildingBlocks.Messaging.CloudStorageIntegrationEvents;
using BuildingBlocks.Messaging.SignatureIntegrationEvents;
using BuildingBlocks.Persistence;
using Microsoft.Extensions.Logging;
using TaxVision.CloudStorage.Application.Abstractions;
using TaxVision.CloudStorage.Application.Platform;
using TaxVision.CloudStorage.Domain.Audit;
using TaxVision.CloudStorage.Domain.Files;
using Wolverine;

namespace TaxVision.CloudStorage.Application.Files.SignedDocuments;

/// <summary>PB-11: guarda el plazo y el legal hold que anuncia Firmas. Gana el estado más nuevo.</summary>
public static class SignatureRequestRetentionChangedConsumer
{
    public static async Task Handle(
        SignatureRequestRetentionChangedIntegrationEvent message,
        ISignatureRequestRetentionRepository retentions,
        IUnitOfWork unitOfWork,
        CancellationToken ct
    )
    {
        var current = await retentions.GetAsync(message.TenantId, message.SignatureRequestId, ct);
        if (current is null)
            retentions.Add(
                SignatureRequestRetention.Create(
                    message.TenantId,
                    message.SignatureRequestId,
                    message.CompletedAtUtc,
                    message.RetainUntilUtc,
                    message.LegalHold,
                    message.ChangedAtUtc
                )
            );
        else if (
            !current.Apply(message.CompletedAtUtc, message.RetainUntilUtc, message.LegalHold, message.ChangedAtUtc)
        )
            return;
        await unitOfWork.SaveChangesAsync(ct);
    }
}

/// <summary>
/// CP-16: Firmas purgó la solicitud. Sus PDF (original, firmado y acta) y las imágenes de firma van a la papelera,
/// para que nada quede huérfano. Un archivo con legal hold propio se salta y queda en el log.
/// </summary>
public static class SignatureRequestPurgedConsumer
{
    public static async Task Handle(
        SignatureRequestPurgedIntegrationEvent message,
        ISignatureRequestRetentionRepository retentions,
        IStorageAuditRepository audit,
        IStoragePlatformSettingsProvider platform,
        ISystemClock clock,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        ICorrelationContext correlation,
        ILogger<SignatureRequestRetention> logger,
        CancellationToken ct
    )
    {
        using (correlation.Push(message.CorrelationId))
        {
            var retention = TimeSpan.FromDays((await platform.GetAsync(ct)).RecycleBinRetentionDays);
            var files = await retentions.ListFilesForPurgeAsync(
                message.TenantId,
                message.SignatureRequestId,
                message.SignatureImageFileIds,
                ct
            );
            var deleted = new List<FileObject>();
            foreach (var file in files.Where(file => file.Status != FileStatus.SoftDeleted))
            {
                if (file.SoftDelete(clock.UtcNow, retention).IsFailure)
                {
                    logger.LogWarning(
                        "Signature purge kept file {FileId} of request {SignatureRequestId}: it is on legal hold.",
                        file.Id,
                        message.SignatureRequestId
                    );
                    continue;
                }
                audit.Add(
                    StorageAccessLog.Create(
                        message.TenantId,
                        file.Id,
                        Guid.Empty,
                        "delete.retention",
                        "success",
                        null,
                        null,
                        correlation.CorrelationId,
                        $"reason=signature_purge;request={message.SignatureRequestId}",
                        clock.UtcNow
                    )
                );
                deleted.Add(file);
            }

            if (await retentions.GetAsync(message.TenantId, message.SignatureRequestId, ct) is { } row)
                retentions.Remove(row);
            await unitOfWork.SaveChangesAsync(ct);

            foreach (var file in deleted)
                await bus.PublishAsync(
                    new FileDeletedIntegrationEvent
                    {
                        TenantId = message.TenantId,
                        FileId = file.Id,
                        CreatedBy = file.CreatedBy,
                        CorrelationId = correlation.CorrelationId,
                    }
                );
        }
    }
}
