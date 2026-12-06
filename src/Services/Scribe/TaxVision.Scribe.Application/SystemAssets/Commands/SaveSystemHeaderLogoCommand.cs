using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using TaxVision.Scribe.Application.Abstractions;
using TaxVision.Scribe.Application.Platform;
using TaxVision.Scribe.Domain.Projections;
using Wolverine;

namespace TaxVision.Scribe.Application.SystemAssets.Commands;

/// <summary>SCR-08: el archivo ya es descargable; esta transacción corta solo apunta la fila a él.</summary>
public sealed record SaveSystemHeaderLogoCommand(Guid FileId, long SizeBytes, PlatformOperatorStamp? Operator = null);

public static class SaveSystemHeaderLogoHandler
{
    public static async Task<Result> Handle(
        SaveSystemHeaderLogoCommand command,
        ISystemAssetRefRepository systemAssetRefRepository,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var existing = await systemAssetRefRepository.GetByKeyAsync(SystemAssetKeys.HeaderLogo, ct);
        // V2-F2-L09: id, tipo y tamaño del archivo; nunca los bytes. Se arma antes de tocar la fila.
        var audit = ScribeOperatorAudit.Build(
            command.Operator,
            ScribeOperatorAudit.SystemHeaderLogoReplaced,
            ScribeOperatorAudit.SystemAssetResource,
            SystemAssetKeys.HeaderLogo,
            existing is null
                ? null
                : new
                {
                    fileId = existing.CloudStorageFileId,
                    contentType = existing.ContentType,
                    sizeBytes = existing.SizeBytes,
                },
            new
            {
                fileId = command.FileId,
                contentType = "image/png",
                sizeBytes = command.SizeBytes,
            }
        );
        if (audit.IsFailure)
            return Result.Failure(audit.Error);

        if (existing is not null)
            existing.Update(command.FileId, "image/png", command.SizeBytes, DateTime.UtcNow);
        else
            await systemAssetRefRepository.AddAsync(
                SystemAssetRef.Create(
                    SystemAssetKeys.HeaderLogo,
                    command.FileId,
                    "image/png",
                    command.SizeBytes,
                    DateTime.UtcNow
                ),
                ct
            );

        await unitOfWork.SaveChangesAsync(ct);
        await ScribeOperatorAudit.PublishAsync(bus, audit.Value);
        return Result.Success();
    }
}
