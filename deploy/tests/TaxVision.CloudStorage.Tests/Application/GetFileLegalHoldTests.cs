using TaxVision.CloudStorage.Application.Abstractions;
using TaxVision.CloudStorage.Application.Files.Queries;
using TaxVision.CloudStorage.Domain.Files;

namespace TaxVision.CloudStorage.Tests.Application;

/// <summary>CG-07: Communication pregunta si una grabación está en legal hold antes de borrarla.</summary>
public sealed class GetFileLegalHoldTests
{
    private readonly FakeFileObjectRepository _files = new();
    private readonly FakeHeldFileRepository _held = new();

    [Fact]
    public async Task A_service_sees_that_the_file_is_under_legal_hold()
    {
        var file = OwnerMediatedFiles.Create(OwnerType.Communication, FolderType.Recordings, available: true);
        Assert.True(file.PlaceLegalHold().IsSuccess);
        _files.Seed(file);

        var result = await GetAsync(file, new StorageActorScope(false, null) { IsService = true });

        Assert.True(result.IsSuccess);
        Assert.True(result.Value.IsLegalHeld);
    }

    [Fact]
    public async Task A_file_without_legal_hold_says_so()
    {
        var file = OwnerMediatedFiles.Create(OwnerType.Communication, FolderType.Recordings, available: true);
        _files.Seed(file);

        var result = await GetAsync(file, new StorageActorScope(false, null) { IsService = true });

        Assert.False(result.Value.IsLegalHeld);
    }

    private Task<BuildingBlocks.Results.Result<TaxVision.CloudStorage.Application.Files.FileResponse>> GetAsync(
        FileObject file,
        StorageActorScope scope
    ) => GetFileHandler.Handle(new GetFileQuery(file.TenantId, scope, file.Id), _files, _held, default);
}
