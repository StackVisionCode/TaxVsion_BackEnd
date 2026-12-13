using BuildingBlocks.Contracts.Files;
using BuildingBlocks.Results;
using TaxVision.CloudStorage.Application.Abstractions;
using TaxVision.CloudStorage.Application.Library;
using TaxVision.CloudStorage.Domain.Files;

namespace TaxVision.CloudStorage.Application.Files.RecycleBin;

/// <summary>
/// Adjuntos de notas borradas en la papelera: CloudStorage los oculta a las personas, así que Notes confirma quién
/// puede recuperarlos (su autor o quien gestiona todas las notas).
/// </summary>
internal static class DeletedNoteFiles
{
    // Los más recientes: la papelera guarda pocos días.
    private const int MaxCandidates = 500;

    /// <summary>Ids que esta persona ve en su papelera. Si Notes no responde, ninguno: el resto se lista igual.</summary>
    public static async Task<IReadOnlyCollection<Guid>> ListRecoverableAsync(
        Guid tenantId,
        StorageActorScope scope,
        IFileObjectRepository files,
        IFileOwnerVisibilityClient owners,
        CancellationToken ct
    )
    {
        if (!scope.ExcludesOwnerMediated)
            return [];
        var candidates = (await files.ListSoftDeletedNoteFilesAsync(tenantId, MaxCandidates, ct))
            .Where(file => Confirmed(scope).CanAccess(file))
            .Select(file => file.Id)
            .ToList();
        if (candidates.Count == 0)
            return [];

        var answer = await owners.CheckAsync(FileOwnerService.Notes, candidates, FileVisibilityPurposes.Restore, ct);
        return [.. answer.Visible.Keys];
    }

    /// <summary>Éxito si la persona ve el archivo, o si Notes confirma que puede recuperarlo.</summary>
    public static async Task<Result> AuthorizeAsync(
        FileObject file,
        StorageActorScope scope,
        IFileOwnerVisibilityClient owners,
        CancellationToken ct
    )
    {
        if (scope.CanAccess(file))
            return Result.Success();
        if (!IsNoteFile(file) || !Confirmed(scope).CanAccess(file))
            return Result.Failure(FileErrors.NotFound);

        var answer = await owners.CheckAsync(FileOwnerService.Notes, [file.Id], FileVisibilityPurposes.Restore, ct);
        if (!answer.Available)
            return Result.Failure(LibraryErrors.SourceUnavailable);
        return answer.Visible.ContainsKey(file.Id) ? Result.Success() : Result.Failure(FileErrors.NotFound);
    }

    public static bool IsNoteFile(FileObject file) => file.SourceResourceType == FileReadGate.NoteResourceType;

    // Todo lo demás del alcance (cliente asignado, portal) sigue aplicando.
    private static StorageActorScope Confirmed(StorageActorScope scope) => scope with { HidesOwnerMediated = false };
}
