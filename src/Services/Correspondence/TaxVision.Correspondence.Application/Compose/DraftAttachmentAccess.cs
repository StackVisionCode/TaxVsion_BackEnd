using BuildingBlocks.Results;
using TaxVision.Correspondence.Application.Abstractions;

namespace TaxVision.Correspondence.Application.Compose;

/// <summary>
/// CN-01: un archivo entra a un borrador (y sale en el envío) solo si el empleado lo puede ver en
/// CloudStorage con su propia identidad. Si CloudStorage no contesta, no se adjunta ni se envía.
/// </summary>
public static class DraftAttachmentAccess
{
    public static readonly Error NotAccessible = new(
        "Draft.AttachmentNotAccessible",
        "You don't have access to one of the attached files."
    );

    public static readonly Error Unverifiable = new(
        "Draft.AttachmentUnverifiable",
        "We couldn't confirm access to the attached files. Try again in a moment."
    );

    private static readonly HashSet<string> DeniedCodes =
    [
        "CloudStorageClient.Forbidden",
        "CloudStorageClient.FileNotRegistered",
    ];

    public static async Task<Result<CloudStorageFileMetadata>> EnsureReadableAsync(
        ICloudStorageClient cloudStorage,
        Guid fileId,
        CancellationToken ct
    )
    {
        var metadata = await cloudStorage.GetFileMetadataAsUserAsync(fileId, ct);
        if (metadata.IsSuccess)
            return metadata;
        return Result.Failure<CloudStorageFileMetadata>(
            DeniedCodes.Contains(metadata.Error.Code) ? NotAccessible : Unverifiable
        );
    }

    public static async Task<Result> EnsureAllReadableAsync(
        ICloudStorageClient cloudStorage,
        IEnumerable<Guid> fileIds,
        CancellationToken ct
    )
    {
        foreach (var fileId in fileIds)
        {
            var check = await EnsureReadableAsync(cloudStorage, fileId, ct);
            if (check.IsFailure)
                return Result.Failure(check.Error);
        }
        return Result.Success();
    }
}
