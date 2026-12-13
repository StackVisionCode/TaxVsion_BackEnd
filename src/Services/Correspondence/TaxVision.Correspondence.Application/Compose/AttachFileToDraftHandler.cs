using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using Microsoft.Extensions.Logging;
using TaxVision.Correspondence.Application.Abstractions;
using TaxVision.Correspondence.Domain.Compose;

namespace TaxVision.Correspondence.Application.Compose;

/// <summary>
/// Fase 12 — HTTP-triggered, no un consumer Wolverine (no empuja correlación). Solo guarda una referencia
/// al archivo, nunca bytes.
/// <para>
/// CN-01: antes de adjuntar, CloudStorage confirma con la identidad del empleado que él ve el archivo
/// (asignaciones, privados, reglas por archivo). Si dice que no o no contesta, no se adjunta: Postmaster
/// descarga con el token de servicio, así que el acceso del empleado se decide aquí y al enviar.
/// </para>
/// </summary>
public static class AttachFileToDraftHandler
{
    public static async Task<Result> Handle(
        AttachFileToDraftCommand command,
        IDraftRepository drafts,
        ICloudStorageClient cloudStorage,
        IUnitOfWork unitOfWork,
        ILogger<AttachFileToDraftCommand> logger,
        CancellationToken ct
    )
    {
        var draft = await drafts.GetByIdAsync(command.TenantId, command.DraftId, ct);
        if (draft is null)
            return Result.Failure(new Error("Draft.NotFound", "The draft was not found for this tenant."));

        var access = await DraftAttachmentAccess.EnsureReadableAsync(cloudStorage, command.FileId, ct);
        if (access.IsFailure)
            return Result.Failure(access.Error);
        WarnOnMetadataMismatch(command, access.Value, logger);

        var attachmentRefResult = DraftAttachmentRef.Create(
            command.FileId,
            command.Filename,
            command.ContentType,
            command.SizeBytes
        );
        if (attachmentRefResult.IsFailure)
            return Result.Failure(attachmentRefResult.Error);

        var attachResult = draft.AttachFile(attachmentRefResult.Value);
        if (attachResult.IsFailure)
            return attachResult;

        await unitOfWork.SaveChangesAsync(ct);
        return Result.Success();
    }

    private static void WarnOnMetadataMismatch(
        AttachFileToDraftCommand command,
        CloudStorageFileMetadata metadata,
        ILogger<AttachFileToDraftCommand> logger
    )
    {
        if (metadata.SizeBytes == command.SizeBytes && metadata.ContentType == command.ContentType)
            return;
        logger.LogWarning(
            "File {FileId} metadata mismatch when attaching to draft {DraftId}: caller supplied {CallerContentType}/{CallerSizeBytes}, CloudStorage reports {ActualContentType}/{ActualSizeBytes}.",
            command.FileId,
            command.DraftId,
            command.ContentType,
            command.SizeBytes,
            metadata.ContentType,
            metadata.SizeBytes
        );
    }
}
