using BuildingBlocks.Authorization;
using TaxVision.CloudStorage.Application.Library;
using TaxVision.CloudStorage.Application.Library.Queries;
using TaxVision.CloudStorage.Domain.Files;

namespace TaxVision.CloudStorage.Tests.Application.Library;

/// <summary>Origen «Vehicle photos» (VEH-003, VEH-013): por SQL, con mileage.view y siempre recortado.</summary>
public sealed class LibrarySourceCapabilityTests
{
    [Fact]
    public void Vehicle_photos_can_preview_follows_mileage_view_and_other_sources_follow_file_download()
    {
        var access = new LibraryAccess(
            [LibrarySource.Documents, LibrarySource.VehiclePhotos],
            CanDownload: false,
            ViewAll: true,
            ExplorerRestrict: false,
            AssignedCustomerIds: [],
            Openable: [LibrarySource.VehiclePhotos]
        );

        var sources = GetLibrarySourcesHandler.Handle(new GetLibrarySourcesQuery(access)).Sources;

        var documents = Assert.Single(sources, s => s.Id == "documents");
        var photos = Assert.Single(sources, s => s.Id == "vehicle_photos");
        Assert.False(documents.CanPreview);
        Assert.False(documents.CanDownload);
        Assert.True(photos.CanPreview);
        Assert.True(photos.CanDownload);
    }
}
