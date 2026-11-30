using BuildingBlocks.Authorization;
using TaxVision.CloudStorage.Application.Library;
using TaxVision.CloudStorage.Application.Library.Queries;
using TaxVision.CloudStorage.Domain.Files;

namespace TaxVision.CloudStorage.Tests.Application.Library;

/// <summary>Origen «Vehicle photos» (VEH-003, VEH-013): por SQL, con mileage.view y siempre recortado.</summary>
public sealed class LibrarySourceVehiclePhotosTests
{
    [Fact]
    public void Classifies_customer_vehicle_photos_with_declared_source() =>
        Assert.Equal(
            LibrarySource.VehiclePhotos,
            LibrarySourceCatalog.Classify(OwnerType.Customer, FolderType.VehiclePhotos, "vehicle", "photo")
        );

    [Fact]
    public void Undeclared_or_other_folder_is_not_in_the_library()
    {
        Assert.Null(LibrarySourceCatalog.Classify(OwnerType.Customer, FolderType.VehiclePhotos, null, null));
        Assert.Null(LibrarySourceCatalog.Classify(OwnerType.Customer, FolderType.Other, "vehicle", "photo"));
        Assert.Null(LibrarySourceCatalog.Classify(OwnerType.Tenant, FolderType.VehiclePhotos, "vehicle", "photo"));
    }

    [Fact]
    public void Source_needs_mileage_view_and_the_mileage_module()
    {
        var definition = LibrarySourceCatalog.Get(LibrarySource.VehiclePhotos);

        Assert.Equal("vehicle_photos", definition.Id);
        Assert.Equal([MileagePermissions.View], definition.ReadPermissions);
        Assert.Equal("mileage", definition.Module);
        Assert.Equal(MileagePermissions.View, definition.OpenPermission);
        Assert.Contains(definition, LibrarySourceCatalog.Published);
    }

    [Fact]
    public void Source_is_always_restricted_to_assigned_customers()
    {
        var definition = LibrarySourceCatalog.Get(LibrarySource.VehiclePhotos);
        var access = LibraryAccessPolicyTests.Access([LibrarySource.VehiclePhotos], viewAll: false);

        Assert.True(definition.AlwaysRestrict);
        Assert.False(definition.RowScoped);
        Assert.True(LibraryAccessPolicy.IsRestricted(access, LibrarySource.VehiclePhotos));
    }

    [Fact]
    public void Open_in_targets_the_vehicle_and_its_customer()
    {
        var (file, vehicle, customer) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());

        var openIn = LibrarySourceCatalog.OpenInOf(LibrarySource.VehiclePhotos, file, vehicle, customer);

        Assert.Equal("vehicle", openIn.ResourceType);
        Assert.Equal(vehicle, openIn.ResourceId);
        Assert.Equal(customer, openIn.CustomerId);
        Assert.Equal(
            "vehicle_photo",
            LibrarySourceCatalog.KindOf(LibrarySource.VehiclePhotos, OwnerType.Customer, "photo")
        );
    }
}
