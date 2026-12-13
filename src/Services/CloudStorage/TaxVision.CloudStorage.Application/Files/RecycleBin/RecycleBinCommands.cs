using BuildingBlocks.Messaging.CloudStorageIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TaxVision.CloudStorage.Application.Abstractions;
using TaxVision.CloudStorage.Application.Configuration;
using TaxVision.CloudStorage.Application.Files.Commands;
using TaxVision.CloudStorage.Application.Library;
using TaxVision.CloudStorage.Domain.Audit;
using TaxVision.CloudStorage.Domain.Files;
using TaxVision.CloudStorage.Domain.Folders;
using Wolverine;

namespace TaxVision.CloudStorage.Application.Files.RecycleBin;

/// <summary>Fase C1 — recupera un archivo de la papelera. No toca cuota (ver TenantStorageLimit.ReleaseUsed).</summary>
public sealed record RestoreFileCommand(
    Guid TenantId,
    Guid ActorId,
    StorageActorScope Scope,
    Guid FileId,
    RequestAuditContext Audit
);

public static class RestoreFileHandler
{
    public static async Task<Result<FileResponse>> Handle(
        RestoreFileCommand command,
        IFileObjectRepository files,
        IFileOwnerVisibilityClient owners,
        IStorageAuditRepository audit,
        ISystemClock clock,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var loaded = await LoadFile(command, files, owners, ct);
        if (loaded.IsFailure)
            return Result.Failure<FileResponse>(loaded.Error);

        var file = loaded.Value;
        // Una foto de perfil no se restaura: se reemplaza subiendo otra (Auth/Customer ya apuntan a la nueva).
        if (UploadRegistration.IsReservedForServices(file.FolderType))
            return Result.Failure<FileResponse>(FileErrors.FolderReserved);

        var restored = file.Restore();
        if (restored.IsFailure)
            return Result.Failure<FileResponse>(restored.Error);

        await PersistAndPublish(
            command,
            [file, .. await RestoreRestOfNote(file, files, ct)],
            audit,
            clock,
            unitOfWork,
            bus,
            ct
        );
        return Result.Success(FileResponseMapper.Map(file));
    }

    private static async Task<Result<FileObject>> LoadFile(
        RestoreFileCommand command,
        IFileObjectRepository files,
        IFileOwnerVisibilityClient owners,
        CancellationToken ct
    )
    {
        var file = await files.GetAsync(command.TenantId, command.FileId, ct);
        if (file is null)
            return Result.Failure<FileObject>(FileErrors.NotFound);
        // Mismo alcance que la descarga por id: lo que la persona no ve, no existe.
        var authorized = await DeletedNoteFiles.AuthorizeAsync(file, command.Scope, owners, ct);
        return authorized.IsFailure ? Result.Failure<FileObject>(authorized.Error) : Result.Success(file);
    }

    // La nota vuelve entera: los demás adjuntos que cayeron con ella salen también de la papelera.
    private static async Task<IReadOnlyList<FileObject>> RestoreRestOfNote(
        FileObject file,
        IFileObjectRepository files,
        CancellationToken ct
    )
    {
        if (!DeletedNoteFiles.IsNoteFile(file) || file.SourceResourceId is not { } noteId)
            return [];
        var trashed = await files.ListSoftDeletedByNoteAsync(file.TenantId, noteId, ct);
        return [.. trashed.Where(other => other.Id != file.Id && other.Restore().IsSuccess)];
    }

    private static async Task PersistAndPublish(
        RestoreFileCommand command,
        IReadOnlyList<FileObject> restored,
        IStorageAuditRepository audit,
        ISystemClock clock,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        foreach (var file in restored)
            audit.Add(
                StorageAccessLog.Create(
                    command.TenantId,
                    file.Id,
                    command.ActorId,
                    "restore",
                    "success",
                    command.Audit.IpAddress,
                    command.Audit.UserAgent,
                    command.Audit.CorrelationId,
                    null,
                    clock.UtcNow
                )
            );
        await unitOfWork.SaveChangesAsync(ct);
        foreach (var file in restored)
            await bus.PublishAsync(
                new FileRestoredIntegrationEvent
                {
                    TenantId = command.TenantId,
                    FileId = file.Id,
                    CreatedBy = file.CreatedBy,
                    CorrelationId = command.Audit.CorrelationId,
                }
            );
    }
}

/// <summary>
/// Restaura una carpeta borrada desde la papelera: revierte el soft-delete de TODO su batch
/// (la carpeta, sus subcarpetas y sus archivos), devolviéndolos a su jerarquía original.
/// </summary>
public sealed record RestoreFolderCommand(Guid TenantId, Guid ActorId, Guid FolderId, RequestAuditContext Audit);

public static class RestoreFolderHandler
{
    public static async Task<Result> Handle(
        RestoreFolderCommand command,
        IFolderRepository folders,
        IFileObjectRepository files,
        IStorageAuditRepository audit,
        ISystemClock clock,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var root = await folders.GetAsync(command.TenantId, command.FolderId, ct);
        // Solo se restaura desde una RAÍZ de papelera válida (borrada y cabeza de su batch).
        if (root is null || !root.IsDeleted || root.DeletedBatchId != root.Id)
            return Result.Failure(FolderErrors.NotDeleted);
        var batchId = root.Id;

        // Mientras estuvo en la papelera pudo crearse otra con ese nombre: el índice único la rechazaría.
        if (
            root.Category is null
            && await folders.NameExistsUnderParentAsync(
                command.TenantId,
                root.ParentFolderId,
                root.Name,
                root.OwnerType,
                root.OwnerId,
                root.Id,
                ct
            )
        )
            return Result.Failure(FolderErrors.NameAlreadyExists);

        foreach (var folder in await folders.ListBatchAsync(command.TenantId, batchId, ct))
            folder.Restore();

        var restored = await files.ListByDeletedBatchAsync(command.TenantId, batchId, ct);
        foreach (var file in restored)
            file.Restore();

        audit.Add(
            StorageAccessLog.Create(
                command.TenantId,
                root.Id,
                command.ActorId,
                "folder.restore",
                "success",
                command.Audit.IpAddress,
                command.Audit.UserAgent,
                command.Audit.CorrelationId,
                $"batch={batchId}",
                clock.UtcNow
            )
        );
        await unitOfWork.SaveChangesAsync(ct);

        foreach (var file in restored)
            await bus.PublishAsync(
                new FileRestoredIntegrationEvent
                {
                    TenantId = command.TenantId,
                    FileId = file.Id,
                    CreatedBy = file.CreatedBy,
                    CorrelationId = command.Audit.CorrelationId,
                }
            );
        return Result.Success();
    }
}

/// <summary>
/// Fase C1 — purga inmediata y manual de TODO lo que hay en la papelera del tenant,
/// sin esperar a que venza la retencion (esa purga automatica es
/// RecycleBinPurgeService, el job diario). Ambas rutas comparten RecycleBinPurger
/// para el borrado fisico — evita reimplementar la misma logica dos veces.
/// </summary>
public sealed record EmptyRecycleBinCommand(Guid TenantId, Guid ActorId, RequestAuditContext Audit);

public static class EmptyRecycleBinHandler
{
    private const int MaxBatchSize = 500;

    public static async Task<int> Handle(
        EmptyRecycleBinCommand command,
        IFileObjectRepository files,
        IFolderRepository folders,
        IStorageLimitRepository limits,
        IStorageAuditRepository audit,
        IObjectStorage storage,
        IMultipartUploadStorage multipartStorage,
        IOptions<CloudStorageOptions> options,
        ISystemClock clock,
        IUnitOfWork unitOfWork,
        ILogger<EmptyRecycleBinCommand> logger,
        CancellationToken ct
    )
    {
        // Purga TODOS los archivos de la papelera (sueltos y de batch de carpeta).
        var candidates = await files.ListSoftDeletedAsync(command.TenantId, 0, MaxBatchSize, ct);
        var purgedCount = await PurgeEach(
            candidates,
            command,
            options.Value,
            files,
            limits,
            audit,
            storage,
            multipartStorage,
            clock,
            logger,
            ct
        );

        // Elimina también las filas de carpeta borradas (sus archivos ya se purgaron arriba).
        var roots = await folders.ListSoftDeletedRootsAsync(command.TenantId, 0, MaxBatchSize, ct);
        foreach (var root in roots)
        {
            foreach (var folder in await folders.ListBatchAsync(command.TenantId, root.Id, ct))
                folders.Remove(folder);
        }

        await unitOfWork.SaveChangesAsync(ct);
        return purgedCount;
    }

    private static async Task<int> PurgeEach(
        IReadOnlyList<FileObject> candidates,
        EmptyRecycleBinCommand command,
        CloudStorageOptions options,
        IFileObjectRepository files,
        IStorageLimitRepository limits,
        IStorageAuditRepository audit,
        IObjectStorage storage,
        IMultipartUploadStorage multipartStorage,
        ISystemClock clock,
        ILogger logger,
        CancellationToken ct
    )
    {
        var purgedCount = 0;
        foreach (var file in candidates)
        {
            var purged = await RecycleBinPurger.PurgeAsync(
                file,
                "manual",
                options,
                files,
                limits,
                audit,
                storage,
                multipartStorage,
                clock,
                command.ActorId,
                command.Audit.CorrelationId,
                logger,
                ct
            );
            if (purged)
                purgedCount++;
        }
        return purgedCount;
    }
}
