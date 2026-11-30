using TaxVision.CloudStorage.Domain.Files;

namespace TaxVision.CloudStorage.Tests.Application;

/// <summary>Foto de vehículo de prueba: dueño Customer, carpeta VehiclePhotos, origen vehicle/photo de Mobile.</summary>
internal static class VehiclePhotoTestFiles
{
    public static FileObject Photo(
        Guid tenantId,
        Guid customerId,
        Guid? vehicleId = null,
        bool declared = true,
        bool available = true
    )
    {
        var now = DateTime.UtcNow;
        var fileId = Guid.NewGuid();
        var file = FileObject
            .Register(
                fileId,
                tenantId,
                OwnerType.Customer,
                customerId,
                FolderType.VehiclePhotos,
                null,
                ObjectKey
                    .Create(
                        $"tenants/{tenantId:N}/customer/{customerId:N}/{FolderType.VehiclePhotos.ToSegment()}/{fileId:N}.webp"
                    )
                    .Value,
                "vehicle-ABC-1.webp",
                "image/webp",
                2048,
                Guid.NewGuid(),
                now,
                now.AddHours(1)
            )
            .Value;
        if (declared)
            Assert.True(
                file.DeclareSource(
                    FileSourceDeclaration.Create("mobile", "vehicle", vehicleId ?? Guid.NewGuid(), "photo", null).Value,
                    now
                ).IsSuccess
            );
        if (available)
        {
            Assert.True(file.MarkPendingScan(now).IsSuccess);
            Assert.True(file.MarkScanning().IsSuccess);
            Assert.True(
                file.MarkAvailable(ChecksumSha256.Create(AvatarTestFiles.Sha256).Value, "image/webp", now).IsSuccess
            );
        }
        return file;
    }
}
