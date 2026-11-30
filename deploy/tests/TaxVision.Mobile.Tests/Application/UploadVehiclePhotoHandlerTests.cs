using BuildingBlocks.Imaging;
using BuildingBlocks.Messaging.CloudStorageIntegrationEvents;
using BuildingBlocks.Results;
using BuildingBlocks.Web.Common;
using Microsoft.EntityFrameworkCore;
using TaxVision.Mobile.Application.Vehicles.Abstractions;
using TaxVision.Mobile.Application.Vehicles.Commands;
using TaxVision.Mobile.Domain.Vehicles;
using TaxVision.Mobile.Infrastructure.Persistence;
using TaxVision.Mobile.Infrastructure.Persistence.Repositories;
using static TaxVision.Mobile.Tests.Application.VehiclePhotoTestKit;

namespace TaxVision.Mobile.Tests.Application;

public sealed class UploadVehiclePhotoHandlerTests
{
    [Fact]
    public async Task Saves_the_pending_before_publishing()
    {
        var name = Guid.NewGuid().ToString();
        using var db = Database(name);
        var vehicle = await SeedAsync(db, Guid.NewGuid(), Guid.NewGuid());
        var (bus, recorder) = RecordingBus.Create();
        Guid? pendingAtPublish = null;
        recorder.OnPublish = _ =>
        {
            using var other = Database(name);
            pendingAtPublish = other.Vehicles.IgnoreQueryFilters().Single(x => x.Id == vehicle.Id).Photo.PendingFileId;
        };

        var result = await Upload(db, vehicle, bus);

        Assert.True(result.IsSuccess);
        Assert.Equal(result.Value.FileId, pendingAtPublish);
    }

    [Fact]
    public async Task Another_customers_vehicle_is_not_found_and_the_image_is_not_decoded()
    {
        using var db = Database();
        var vehicle = await SeedAsync(db, Guid.NewGuid(), Guid.NewGuid());
        var normalizer = new FakeNormalizer();
        var (bus, recorder) = RecordingBus.Create();

        var result = await UploadVehiclePhotoHandler.Handle(
            new(vehicle.TenantId, Guid.NewGuid(), Guid.NewGuid(), vehicle.Id, [1, 2, 3]),
            new VehicleRepository(db),
            normalizer,
            new FakeStorage(),
            db,
            bus,
            new CorrelationContext(),
            TimeProvider.System,
            default
        );

        Assert.Equal(VehicleErrors.NotFound, result.Error);
        Assert.Equal(0, normalizer.Calls);
        Assert.Empty(recorder.Published);
    }

    [Fact]
    public async Task Published_message_declares_customer_owner_vehicle_photos_and_the_source()
    {
        using var db = Database();
        var vehicle = await SeedAsync(db, Guid.NewGuid(), Guid.NewGuid(), plate: "ab 12/c");
        var (bus, recorder) = RecordingBus.Create();
        var actor = Guid.NewGuid();

        var result = await Upload(db, vehicle, bus, actor);

        var saved = Assert.IsType<SaveFileRequestedIntegrationEvent>(Assert.Single(recorder.Published));
        Assert.Equal(result.Value.FileId, saved.FileId);
        Assert.Equal(vehicle.TenantId, saved.TenantId);
        Assert.Equal("mobile", saved.RequestingService);
        Assert.Equal("Customer", saved.OwnerType);
        Assert.Equal(vehicle.CustomerId, saved.OwnerId);
        Assert.Equal("VehiclePhotos", saved.FolderType);
        Assert.Equal("vehicle", saved.SourceResourceType);
        Assert.Equal(vehicle.Id, saved.SourceResourceId);
        Assert.Equal("photo", saved.SourceRole);
        Assert.Equal("vehicle-AB-12-C.webp", saved.OriginalName);
        Assert.Equal("image/webp", saved.ContentType);
        Assert.Equal(FakeNormalizer.Output.LongLength, saved.SizeBytes);
        Assert.Equal(actor, saved.ActorId);
        Assert.Equal(FakeStorage.Bucket, saved.SourceBucket);
        Assert.Equal($"mobile/vehicle-photos/{saved.FileId:N}.webp", saved.SourceObjectKey);
    }

    [Fact]
    public async Task Storage_failure_leaves_the_vehicle_untouched()
    {
        using var db = Database();
        var current = Guid.NewGuid();
        var vehicle = await SeedAsync(db, Guid.NewGuid(), Guid.NewGuid(), current: current);
        var (bus, recorder) = RecordingBus.Create();

        var result = await Upload(db, vehicle, bus, storage: new FakeStorage(fails: true));

        Assert.Equal(VehiclePhotoErrors.StorageUnavailable, result.Error);
        Assert.Empty(recorder.Published);
        var reloaded = await ReloadAsync(db, vehicle.Id);
        Assert.Equal(current, reloaded.Photo.CurrentFileId);
        Assert.Null(reloaded.Photo.PendingFileId);
    }

    [Fact]
    public async Task Normalizer_rejection_keeps_its_limits_under_the_vehicle_photo_code()
    {
        using var db = Database();
        var vehicle = await SeedAsync(db, Guid.NewGuid(), Guid.NewGuid());
        var (bus, _) = RecordingBus.Create();

        var result = await Upload(db, vehicle, bus, normalizer: new FakeNormalizer(BoundedImageErrors.TooSmall(200)));

        Assert.Equal("Vehicle.Photo.TooSmall", result.Error.Code);
        Assert.Equal(200, result.Error.Params!["minSide"]);
    }

    private static Task<Result<UploadVehiclePhotoResponse>> Upload(
        MobileDbContext db,
        Vehicle vehicle,
        Wolverine.IMessageBus bus,
        Guid? actor = null,
        FakeStorage? storage = null,
        FakeNormalizer? normalizer = null
    ) =>
        UploadVehiclePhotoHandler.Handle(
            new(vehicle.TenantId, vehicle.CustomerId, actor ?? Guid.NewGuid(), vehicle.Id, [1, 2, 3]),
            new VehicleRepository(db),
            normalizer ?? new FakeNormalizer(),
            storage ?? new FakeStorage(),
            db,
            bus,
            new CorrelationContext(),
            TimeProvider.System,
            default
        );

    private sealed class FakeNormalizer(Error? failure = null) : IBoundedImageNormalizer
    {
        public static readonly byte[] Output = [0x52, 0x49, 0x46, 0x46, 1, 2, 3, 4];
        public int Calls { get; private set; }

        public Task<Result<NormalizedImage>> NormalizeAsync(
            Stream input,
            CancellationToken cancellationToken = default
        ) => Task.FromResult(Normalize([]));

        public Result<NormalizedImage> Normalize(ReadOnlySpan<byte> input)
        {
            Calls++;
            return failure is null
                ? Result.Success(new NormalizedImage(Output, "image/webp", 1280, 720, "hash"))
                : Result.Failure<NormalizedImage>(failure);
        }
    }

    private sealed class FakeStorage(bool fails = false) : IVehiclePhotoStorage
    {
        public const string Bucket = "taxvision-temp";

        public Task<Result<VehiclePhotoSource>> StageAsync(
            Guid tenantId,
            Guid fileId,
            byte[] content,
            string contentType,
            CancellationToken ct
        ) =>
            Task.FromResult(
                fails
                    ? Result.Failure<VehiclePhotoSource>(new Error("CloudStorageClient.RequestFailed", "down"))
                    : Result.Success(new VehiclePhotoSource(Bucket, $"mobile/vehicle-photos/{fileId:N}.webp"))
            );
    }
}
