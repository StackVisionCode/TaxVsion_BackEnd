using BuildingBlocks.Messaging.CloudStorageIntegrationEvents;
using BuildingBlocks.Web.Common;
using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.Mobile.Application.Vehicles.Photos;
using TaxVision.Mobile.Domain.Vehicles;
using TaxVision.Mobile.Infrastructure.Persistence;
using TaxVision.Mobile.Infrastructure.Persistence.Repositories;
using static TaxVision.Mobile.Tests.Application.VehiclePhotoTestKit;

namespace TaxVision.Mobile.Tests.Application;

public sealed class VehiclePhotoScanResultConsumerTests
{
    [Fact]
    public async Task Available_of_the_pending_becomes_current_and_requests_deletion_of_the_previous()
    {
        using var db = Database();
        var (previous, pending) = (Guid.NewGuid(), Guid.NewGuid());
        var vehicle = await SeedAsync(db, Guid.NewGuid(), Guid.NewGuid(), current: previous, pending: pending);
        var (bus, recorder) = RecordingBus.Create();

        await Available(db, bus, vehicle, pending);

        var reloaded = await ReloadAsync(db, vehicle.Id);
        Assert.Equal(pending, reloaded.Photo.CurrentFileId);
        Assert.Null(reloaded.Photo.PendingFileId);
        var deletion = Assert.IsType<FilesDeletionRequestedIntegrationEvent>(Assert.Single(recorder.Published));
        Assert.Equal(VehiclePhotoMessages.Reasons.Replaced, deletion.Reason);
        Assert.Equal("mobile.vehicle_photos", deletion.SourceService);
        var target = Assert.Single(deletion.Files);
        Assert.Equal(previous, target.FileId);
        Assert.Equal("Customer", target.ExpectedOwnerType);
        Assert.Equal(vehicle.CustomerId, target.ExpectedOwnerId);
        Assert.Equal("VehiclePhotos", target.ExpectedFolderType);
    }

    [Fact]
    public async Task Available_twice_is_a_no_op()
    {
        using var db = Database();
        var pending = Guid.NewGuid();
        var vehicle = await SeedAsync(db, Guid.NewGuid(), Guid.NewGuid(), pending: pending);
        var (bus, recorder) = RecordingBus.Create();

        await Available(db, bus, vehicle, pending);
        await Available(db, bus, vehicle, pending);

        Assert.Empty(recorder.Published);
        Assert.Equal(pending, (await ReloadAsync(db, vehicle.Id)).Photo.CurrentFileId);
    }

    [Fact]
    public async Task Available_of_a_replaced_pending_is_deleted_as_orphan()
    {
        using var db = Database();
        var (first, second) = (Guid.NewGuid(), Guid.NewGuid());
        var vehicle = await SeedAsync(db, Guid.NewGuid(), Guid.NewGuid(), pending: second);
        var (bus, recorder) = RecordingBus.Create();

        await Available(db, bus, vehicle, first);

        var deletion = Assert.IsType<FilesDeletionRequestedIntegrationEvent>(Assert.Single(recorder.Published));
        Assert.Equal(VehiclePhotoMessages.Reasons.Orphaned, deletion.Reason);
        Assert.Equal(first, Assert.Single(deletion.Files).FileId);
        Assert.Equal(second, (await ReloadAsync(db, vehicle.Id)).Photo.PendingFileId);
    }

    [Fact]
    public async Task Available_after_the_sweep_is_deleted_as_orphan()
    {
        using var db = Database();
        var pending = Guid.NewGuid();
        var vehicle = await SeedAsync(db, Guid.NewGuid(), Guid.NewGuid(), pending: pending);
        var stored = await ReloadAsync(db, vehicle.Id);
        stored.DiscardPendingPhoto(pending, VehiclePhotoFailure.TimedOut);
        await db.SaveChangesAsync();
        var (bus, recorder) = RecordingBus.Create();

        await Available(db, bus, vehicle, pending);

        Assert.Equal(VehiclePhotoMessages.Reasons.Orphaned, Deletion(recorder).Reason);
        Assert.Null((await ReloadAsync(db, vehicle.Id)).Photo.CurrentFileId);
    }

    [Theory]
    [InlineData("infected", "infected")]
    [InlineData("blocked", "blocked")]
    [InlineData("rejected", "rejected")]
    [InlineData("quota", "storage_full")]
    public async Task Infected_blocked_or_rejected_keeps_the_current(string outcome, string failureCode)
    {
        using var db = Database();
        var (current, pending) = (Guid.NewGuid(), Guid.NewGuid());
        var vehicle = await SeedAsync(db, Guid.NewGuid(), Guid.NewGuid(), current: current, pending: pending);
        var repository = new VehicleRepository(db);
        var correlation = new CorrelationContext();

        await (
            outcome switch
            {
                "infected" => VehiclePhotoScanResultConsumer.Handle(
                    new FileInfectedDetectedIntegrationEvent
                    {
                        TenantId = vehicle.TenantId,
                        FileId = pending,
                        ObjectKey = "k",
                        ScanReport = "EICAR",
                        OwnerType = "Customer",
                        OwnerId = vehicle.CustomerId,
                        FolderType = "VehiclePhotos",
                    },
                    repository,
                    db,
                    correlation,
                    default
                ),
                "blocked" => VehiclePhotoScanResultConsumer.Handle(
                    new FileBlockedByPolicyIntegrationEvent
                    {
                        TenantId = vehicle.TenantId,
                        FileId = pending,
                        ObjectKey = "k",
                        PolicyReason = "nsfw",
                        CreatedBy = Guid.NewGuid(),
                        OwnerType = "Customer",
                        OwnerId = vehicle.CustomerId,
                        FolderType = "VehiclePhotos",
                    },
                    repository,
                    db,
                    correlation,
                    default
                ),
                _ => VehiclePhotoScanResultConsumer.Handle(
                    new FileSaveRejectedIntegrationEvent
                    {
                        TenantId = vehicle.TenantId,
                        FileId = pending,
                        RequestingService = "mobile",
                        OwnerType = "Customer",
                        OwnerId = vehicle.CustomerId,
                        FolderType = "VehiclePhotos",
                        Reason = outcome == "quota" ? "StorageQuota.Exceeded" : "UploadPolicy",
                    },
                    repository,
                    db,
                    correlation,
                    default
                ),
            }
        );

        var reloaded = await ReloadAsync(db, vehicle.Id);
        Assert.Equal(current, reloaded.Photo.CurrentFileId);
        Assert.Null(reloaded.Photo.PendingFileId);
        var response = TaxVision.Mobile.Application.Vehicles.VehiclePhotoResponse.From(reloaded.Photo)!;
        Assert.Equal("failed", response.Status);
        Assert.Equal(failureCode, response.FailureCode);
        Assert.Equal(current, response.FileId);
    }

    [Fact]
    public async Task Under_review_does_not_expire()
    {
        using var db = Database();
        var pending = Guid.NewGuid();
        var vehicle = await SeedAsync(db, Guid.NewGuid(), Guid.NewGuid(), pending: pending);

        await VehiclePhotoScanResultConsumer.Handle(
            new FilePendingReviewIntegrationEvent
            {
                TenantId = vehicle.TenantId,
                FileId = pending,
                ObjectKey = "k",
                Reason = "review",
                OwnerType = "Customer",
                OwnerId = vehicle.CustomerId,
                FolderType = "VehiclePhotos",
            },
            new VehicleRepository(db),
            db,
            new CorrelationContext(),
            default
        );

        var reloaded = await ReloadAsync(db, vehicle.Id);
        Assert.False(reloaded.IsPendingPhotoExpired(Now.AddDays(1)));
        Assert.Equal(
            "in_review",
            TaxVision.Mobile.Application.Vehicles.VehiclePhotoResponse.From(reloaded.Photo)!.Status
        );
    }

    [Fact]
    public async Task Events_of_other_folders_do_not_touch_the_database()
    {
        var (bus, recorder) = RecordingBus.Create();

        await VehiclePhotoScanResultConsumer.Handle(
            new FileAvailableIntegrationEvent
            {
                TenantId = Guid.NewGuid(),
                FileId = Guid.NewGuid(),
                ObjectKey = "k",
                ContentType = "image/webp",
                SizeBytes = 1,
                ChecksumSha256 = "x",
                CreatedBy = Guid.NewGuid(),
                OwnerType = "Customer",
                OwnerId = Guid.NewGuid(),
                FolderType = "Avatars",
            },
            null!,
            null!,
            bus,
            new CorrelationContext(),
            TimeProvider.System,
            NullLogger<Vehicle>.Instance,
            default
        );

        Assert.Empty(recorder.Published);
    }

    private static Task Available(MobileDbContext db, Wolverine.IMessageBus bus, Vehicle vehicle, Guid fileId) =>
        VehiclePhotoScanResultConsumer.Handle(
            new FileAvailableIntegrationEvent
            {
                TenantId = vehicle.TenantId,
                FileId = fileId,
                ObjectKey = "k",
                ContentType = "image/webp",
                SizeBytes = 1,
                ChecksumSha256 = "x",
                CreatedBy = Guid.NewGuid(),
                OwnerType = "Customer",
                OwnerId = vehicle.CustomerId,
                FolderType = "VehiclePhotos",
            },
            new VehicleRepository(db),
            db,
            bus,
            new CorrelationContext(),
            ClockAt(Now),
            NullLogger<Vehicle>.Instance,
            default
        );

    private static FilesDeletionRequestedIntegrationEvent Deletion(RecordingBus recorder) =>
        Assert.IsType<FilesDeletionRequestedIntegrationEvent>(Assert.Single(recorder.Published));
}
