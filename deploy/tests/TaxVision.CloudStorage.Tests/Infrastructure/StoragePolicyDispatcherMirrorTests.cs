using TaxVision.CloudStorage.Domain.Files;
using TaxVision.CloudStorage.Infrastructure.Storage;

namespace TaxVision.CloudStorage.Tests.Infrastructure;

// F2-07 (CG-06): las grabaciones y sus transcripciones no se copian a la nube de la oficina: su borrado por
// retención nunca llegaría allá.
public sealed class StoragePolicyDispatcherMirrorTests
{
    [Theory]
    [InlineData(nameof(FolderType.Recordings))]
    [InlineData(nameof(FolderType.Transcripts))]
    [InlineData(nameof(FolderType.RecordingTracks))]
    [InlineData(nameof(FolderType.Avatars))]
    [InlineData(nameof(FolderType.VehiclePhotos))]
    public void Recordings_and_private_media_are_not_mirrored(string folderType)
    {
        Assert.True(StoragePolicyDispatcher.SkipsMirror(folderType));
        Assert.Contains(Enum.Parse<FolderType>(folderType), StoragePolicyDispatcher.MirrorExcludedFolders);
    }

    [Fact]
    public void Documents_are_still_mirrored()
    {
        Assert.False(StoragePolicyDispatcher.SkipsMirror(nameof(FolderType.Documents)));
    }
}
