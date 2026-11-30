using BuildingBlocks.Results;
using Microsoft.Extensions.Options;
using TaxVision.CloudStorage.Application.Abstractions;
using TaxVision.CloudStorage.Application.Configuration;
using TaxVision.CloudStorage.Application.Quotas;
using TaxVision.CloudStorage.Domain.Files;

namespace TaxVision.CloudStorage.Application.Files.Staging;

/// <param name="FileId">Lo genera el servicio, como en <c>SaveFileRequested</c>.</param>
public sealed record StageServiceFileCommand(
    Guid TenantId,
    Guid FileId,
    string FolderType,
    string ContentType,
    byte[] Content
);

public sealed record StagedFileResponse(string Bucket, string ObjectKey);

/// <summary>
/// Zona temporal de servicio (VEH-PB): solo deja los bytes en el bucket temporal y devuelve la referencia que
/// después viaja en <c>SaveFileRequested</c>. No crea archivo, no reserva cuota y no toca la base. Valida la
/// carpeta, el tipo y el tamaño contra la política de la carpeta, igual que el alta posterior.
/// </summary>
public static class StageServiceFileHandler
{
    public static async Task<Result<StagedFileResponse>> Handle(
        StageServiceFileCommand command,
        IStorageLimitRepository limits,
        IUploadPolicyResolver policies,
        IStagingObjectWriter writer,
        IOptions<CloudStorageOptions> options,
        CancellationToken ct
    )
    {
        if (!ServiceFileStaging.TryGet(command.FolderType, out var folder, out var target))
            return Result.Failure<StagedFileResponse>(ServiceFileStaging.NotAllowed);
        if (!string.Equals(command.ContentType, target.ContentType, StringComparison.OrdinalIgnoreCase))
            return Result.Failure<StagedFileResponse>(FileErrors.UnsupportedType);
        if (command.Content.Length == 0)
            return Result.Failure<StagedFileResponse>(FileErrors.InvalidSize);
        var maxBytes = await MaxBytesAsync(command.TenantId, folder, limits, policies, ct);
        if (maxBytes is null)
            return Result.Failure<StagedFileResponse>(ServiceFileStaging.Unavailable);
        if (command.Content.LongLength > maxBytes)
            return Result.Failure<StagedFileResponse>(FileErrors.FileTooLarge);

        var bucket = options.Value.TempBucket;
        var key = ServiceFileStaging.ObjectKeyFor(target, command.TenantId, command.FileId);
        try
        {
            await writer.WriteAsync(bucket, key, command.Content, target.ContentType, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return Result.Failure<StagedFileResponse>(ServiceFileStaging.Unavailable);
        }
        return Result.Success(new StagedFileResponse(bucket, key));
    }

    // Mismo tope que aplicará el alta: la política de la carpeta (con su excepción, si la hay).
    private static async Task<long?> MaxBytesAsync(
        Guid tenantId,
        FolderType folder,
        IStorageLimitRepository limits,
        IUploadPolicyResolver policies,
        CancellationToken ct
    )
    {
        if (await limits.GetAsync(tenantId, ct) is not { } limit)
            return null;
        var policy = await policies.ResolveAsync(tenantId, limit, folder, forCustomerPortal: false, ct);
        return policy.MaxFileSizeBytes;
    }
}
