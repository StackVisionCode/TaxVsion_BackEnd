using BuildingBlocks.Common;
using BuildingBlocks.Messaging.CloudStorageIntegrationEvents;
using BuildingBlocks.Persistence;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TaxVision.CloudStorage.Application.Abstractions;
using TaxVision.CloudStorage.Application.Configuration;
using TaxVision.CloudStorage.Application.Quotas;
using TaxVision.CloudStorage.Domain.Audit;
using TaxVision.CloudStorage.Domain.Quotas;
using Wolverine;

namespace TaxVision.CloudStorage.Application.Files.Commands;

/// <summary>Termina de guardar un archivo en espera si ya cabe. Lo despacha HeldFileReleaseService, uno por transacción.</summary>
public sealed record ReleaseHeldFileCommand(Guid TenantId, Guid FileId);

public static class ReleaseHeldFileHandler
{
    public static async Task Handle(
        ReleaseHeldFileCommand command,
        IFileObjectRepository files,
        IStorageLimitRepository limits,
        IStorageReservationRepository reservations,
        IStorageAuditRepository audit,
        IObjectKeyBuilder keyBuilder,
        IObjectStorage storage,
        Folders.ISystemFolderProvisioner systemFolders,
        IOptions<CloudStorageOptions> options,
        IUploadPolicyResolver uploadPolicies,
        HeldFileKeeper heldFiles,
        ISystemClock clock,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        ICorrelationContext correlation,
        ILogger<SaveFileRequestedIntegrationEvent> logger,
        CancellationToken ct
    )
    {
        var held = await heldFiles.GetAsync(command.TenantId, command.FileId, ct);
        if (held is null || await limits.GetAsync(command.TenantId, ct) is null)
            return;

        await SaveFileFromSourceHandler.SaveAsync(
            heldFiles.OriginalRequestOf(held),
            held,
            files,
            limits,
            reservations,
            audit,
            keyBuilder,
            storage,
            systemFolders,
            options,
            uploadPolicies,
            heldFiles,
            clock,
            unitOfWork,
            bus,
            correlation,
            logger,
            ct
        );
    }
}

/// <summary>Borra una grabación que esperó todo su plazo, ya avisado, y se lo dice a quien la pidió.</summary>
public sealed record ExpireHeldFileCommand(Guid TenantId, Guid FileId);

public static class ExpireHeldFileHandler
{
    public static async Task Handle(
        ExpireHeldFileCommand command,
        IHeldFileRepository heldFiles,
        IStorageAuditRepository audit,
        ISystemClock clock,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        ICorrelationContext correlation,
        CancellationToken ct
    )
    {
        var held = await heldFiles.GetAsync(command.TenantId, command.FileId, ct);
        if (held is null || !held.CanExpire(clock.UtcNow))
            return;

        heldFiles.Remove(held);
        audit.Add(
            StorageAccessLog.Create(
                held.TenantId,
                held.Id,
                Guid.Empty,
                "held.expire",
                "success",
                null,
                null,
                correlation.CorrelationId,
                $"service={held.RequestingService};heldAt={held.HeldAtUtc:O}",
                clock.UtcNow
            )
        );
        await unitOfWork.SaveChangesAsync(ct);
        await bus.PublishAsync(
            new FileSaveRejectedIntegrationEvent
            {
                TenantId = held.TenantId,
                FileId = held.Id,
                RequestingService = held.RequestingService,
                OwnerType = held.OwnerType.ToString(),
                OwnerId = held.OwnerId,
                FolderType = held.FolderType.ToString(),
                Reason = QuotaErrors.HeldFileExpiredReason,
                CorrelationId = correlation.CorrelationId,
            }
        );
        await bus.PublishAsync(new DeleteHeldObjectCommand(held.TenantId, held.ObjectKey));
    }
}

/// <summary>Borra el objeto en espera; sale por outbox, cuando la base ya confirmó que se guardó o se descartó.</summary>
public sealed record DeleteHeldObjectCommand(Guid TenantId, string ObjectKey);

public static class DeleteHeldObjectHandler
{
    public static Task Handle(
        DeleteHeldObjectCommand command,
        IObjectStorage storage,
        IOptions<CloudStorageOptions> options,
        CancellationToken ct
    ) => storage.DeleteAsync(options.Value.HeldBucket, command.ObjectKey, ct);
}
