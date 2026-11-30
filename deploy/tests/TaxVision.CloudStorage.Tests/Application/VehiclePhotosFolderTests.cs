using BuildingBlocks.Messaging.CloudStorageIntegrationEvents;
using TaxVision.CloudStorage.Application.Abstractions;
using TaxVision.CloudStorage.Application.Files;
using TaxVision.CloudStorage.Domain.Files;
using TaxVision.CloudStorage.Domain.Files.Events;

namespace TaxVision.CloudStorage.Tests.Application;

/// <summary>Carpeta VehiclePhotos: reservada a servicios, solo por su dueño y con su declaración de origen.</summary>
public sealed class VehiclePhotosFolderTests
{
    [Fact]
    public void Vehicle_photos_are_owner_mediated() =>
        Assert.True(FileReadGate.IsOwnerMediated(VehiclePhotoTestFiles.Photo(Guid.NewGuid(), Guid.NewGuid())));

    [Fact]
    public void Vehicle_photos_live_under_their_own_key_segment() =>
        Assert.Equal("vehicle-photos", FolderType.VehiclePhotos.ToSegment());

    [Fact]
    public void Accepts_vehicle_photo_only_for_customer_and_vehicle_photos()
    {
        Assert.True(FileSourceCatalog.Accepts("vehicle", "photo", OwnerType.Customer, FolderType.VehiclePhotos));
        Assert.False(FileSourceCatalog.Accepts("vehicle", "photo", OwnerType.Customer, FolderType.Other));
        Assert.False(FileSourceCatalog.Accepts("vehicle", "photo", OwnerType.Tenant, FolderType.VehiclePhotos));
        Assert.False(FileSourceCatalog.Accepts("vehicle", "logo", OwnerType.Customer, FolderType.VehiclePhotos));
        Assert.Equal("mobile", FileSourceCatalog.ServiceOf("vehicle"));
    }

    [Fact]
    public void An_available_vehicle_photo_never_announces_a_customer_upload()
    {
        var now = DateTime.UtcNow;
        var file = VehiclePhotoTestFiles.Photo(Guid.NewGuid(), Guid.NewGuid(), available: false);
        file.MarkPendingScan(now);
        file.MarkScanning();
        file.ClearDomainEvents();

        file.MarkAvailable(
            ChecksumSha256.Create(AvatarTestFiles.Sha256).Value,
            "image/webp",
            now,
            portalCustomerId: file.OwnerId
        );

        var available = Assert.IsType<FileBecameAvailableDomainEvent>(Assert.Single(file.DomainEvents));
        Assert.Null(available.PortalCustomerId);
    }

    [Fact]
    public void Folder_type_name_matches_what_mobile_publishes() =>
        Assert.Equal("VehiclePhotos", nameof(FolderType.VehiclePhotos));

    [Fact]
    public void Vehicle_photos_are_not_mirrored_to_external_drives()
    {
        var message = new FileAvailableIntegrationEvent
        {
            FileId = Guid.NewGuid(),
            ObjectKey = "k",
            ContentType = "image/webp",
            SizeBytes = 1,
            ChecksumSha256 = "x",
            CreatedBy = Guid.NewGuid(),
            FolderType = "VehiclePhotos",
        };

        Assert.True(
            TaxVision.CloudStorage.Infrastructure.Storage.StoragePolicyDispatcher.SkipsMirror(message.FolderType)
        );
        Assert.True(TaxVision.CloudStorage.Infrastructure.Storage.StoragePolicyDispatcher.SkipsMirror("Avatars"));
        Assert.False(TaxVision.CloudStorage.Infrastructure.Storage.StoragePolicyDispatcher.SkipsMirror("Documents"));
    }
}
