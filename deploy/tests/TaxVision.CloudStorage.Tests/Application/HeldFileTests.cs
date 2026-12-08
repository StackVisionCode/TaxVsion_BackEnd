using BuildingBlocks.Messaging.CloudStorageIntegrationEvents;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TaxVision.CloudStorage.Application.Abstractions;
using TaxVision.CloudStorage.Application.Configuration;
using TaxVision.CloudStorage.Application.Files.Commands;
using TaxVision.CloudStorage.Application.Files.Queries;
using TaxVision.CloudStorage.Application.Folders;
using TaxVision.CloudStorage.Domain.Files;
using TaxVision.CloudStorage.Domain.Platform;
using TaxVision.CloudStorage.Domain.Quotas;
using TaxVision.CloudStorage.Infrastructure.Storage;

namespace TaxVision.CloudStorage.Tests.Application;

/// <summary>Un resultado que nadie puede volver a subir espera en vez de borrarse, y se guarda solo cuando cabe.</summary>
public sealed class HeldFileTests
{
    private static readonly DateTime Now = new(2026, 12, 7, 15, 0, 0, DateTimeKind.Utc);
    private readonly Guid _tenantId = Guid.NewGuid();
    private readonly FakeFileObjectRepository _files = new();
    private readonly FakeHeldFileRepository _held = new();
    private readonly FakeStorageLimitRepository _limits = new();
    private readonly FakeStorageReservationRepository _reservations = new();
    private readonly FakeStorageAuditRepository _audit = new();
    private readonly FakeObjectStorage _storage = new() { SizeToReturn = 600 };
    private readonly FakeMessageBus _bus = new();
    private readonly CloudStorageOptions _options = new();

    [Fact]
    public async Task A_document_that_does_not_fit_keeps_its_bytes_and_its_owner_is_told()
    {
        SeedLimit(maxBytes: 100);
        var evt = Evt("signature", "Signature", "Signatures");

        await SaveAsync(evt);

        var held = Assert.Single(_held.Held);
        Assert.Equal(evt.FileId, held.Id);
        Assert.Equal(600, held.SizeBytes);
        Assert.Null(held.ExpiresAtUtc);
        Assert.Contains((evt.SourceBucket, evt.SourceObjectKey, _options.HeldBucket, held.ObjectKey), _storage.Copied);
        Assert.Empty(_storage.Deleted);
        Assert.Null(await _files.GetAsync(_tenantId, evt.FileId, default));
        var message = Assert.Single(_bus.Published.OfType<FileHeldForQuotaIntegrationEvent>());
        Assert.Equal(("signature", "StorageQuota.Exceeded"), (message.RequestingService, message.Reason));
        Assert.Equal("held", Assert.Single(_audit.Logs).Outcome);
    }

    [Fact]
    public async Task A_file_with_reserved_space_is_saved_even_if_nothing_else_fits()
    {
        var limit = SeedLimit(maxBytes: 1_000);
        limit.Reserve(1_000);
        var evt = Reserved(bytes: 700);

        await SaveAsync(evt);

        Assert.Empty(_held.Held);
        Assert.NotNull(await _files.GetAsync(_tenantId, evt.FileId, default));
        Assert.Equal(1_000, limit.ReservedBytes);
        Assert.Equal(100, _reservations.Reservations.Single().RemainingBytes);
    }

    [Fact]
    public async Task A_file_bigger_than_its_reservation_waits_and_keeps_its_part()
    {
        var limit = SeedLimit(maxBytes: 1_000);
        limit.Reserve(1_000);
        var evt = Reserved(bytes: 500);
        await SaveAsync(evt);

        Assert.Equal(500, _held.Held.Single().ReservedBytes);
        Assert.Equal(0, _reservations.Reservations.Single().Close(Now));

        // Se liberan justo los 100 que le faltaban.
        limit.Release(100);
        await ReleaseAsync(evt.FileId);

        Assert.Empty(_held.Held);
        Assert.NotNull(await _files.GetAsync(_tenantId, evt.FileId, default));
        Assert.Equal(1_000, limit.ReservedBytes);
    }

    private SaveFileRequestedIntegrationEvent Reserved(long bytes)
    {
        var reservation = StorageReservation.Open(_tenantId, Guid.NewGuid(), "signature", bytes, Now);
        _reservations.Add(reservation);
        return Evt("signature", "Signature", "Signatures") with { ReservationId = reservation.Id };
    }

    [Fact]
    public async Task A_redelivered_request_does_not_hold_or_announce_twice()
    {
        SeedLimit(maxBytes: 100);
        var evt = Evt("documents", "Invoice", "Invoices");

        await SaveAsync(evt);
        await SaveAsync(evt);

        Assert.Single(_held.Held);
        Assert.Single(_bus.Published.OfType<FileHeldForQuotaIntegrationEvent>());
    }

    [Fact]
    public async Task With_space_again_the_same_file_is_saved_with_its_source_and_the_held_copy_goes_away()
    {
        var limit = SeedLimit(maxBytes: 100);
        var requestId = Guid.NewGuid();
        var evt = Evt("signature", "Signature", "Signatures") with
        {
            SourceResourceType = "signature_request",
            SourceResourceId = requestId,
            SourceRole = "sealed_master",
        };
        await SaveAsync(evt);
        var held = _held.Held.Single();
        limit.ApplyPlan("pro", 10_000, 10_000);

        await ReleaseAsync(evt.FileId);

        var file = await _files.GetAsync(_tenantId, evt.FileId, default);
        Assert.Equal(FileStatus.PendingScan, file!.Status);
        Assert.Equal(requestId, file.SourceResourceId);
        Assert.Equal(600, limit.ReservedBytes);
        Assert.Empty(_held.Held);
        Assert.Contains(
            _storage.Copied,
            c => c.SourceBucket == _options.HeldBucket && c.DestinationBucket == _options.TempBucket
        );
        // El objeto en espera se borra por outbox, no antes del commit.
        Assert.Empty(_storage.Deleted);
        Assert.Equal(held.ObjectKey, Assert.Single(_bus.Published.OfType<DeleteHeldObjectCommand>()).ObjectKey);
        Assert.Single(_bus.Published.OfType<ScanFileCommand>());
    }

    [Theory]
    [InlineData(599, false)]
    [InlineData(600, true)]
    public async Task A_release_fits_exactly_at_the_limit_and_otherwise_keeps_waiting(long maxBytes, bool saved)
    {
        var limit = SeedLimit(maxBytes: 100);
        var evt = Evt("documents", "Invoice", "Invoices");
        await SaveAsync(evt);
        limit.ApplyPlan("pro", maxBytes, 10_000);

        await ReleaseAsync(evt.FileId);

        Assert.Equal(saved, await _files.GetAsync(_tenantId, evt.FileId, default) is not null);
        Assert.Equal(saved ? 0 : 1, _held.Held.Count);
        Assert.Empty(_bus.Published.OfType<FileSaveRejectedIntegrationEvent>());
        Assert.Single(_bus.Published.OfType<FileHeldForQuotaIntegrationEvent>());
    }

    [Fact]
    public async Task Releasing_twice_saves_once()
    {
        var limit = SeedLimit(maxBytes: 100);
        var evt = Evt("documents", "Invoice", "Invoices");
        await SaveAsync(evt);
        limit.ApplyPlan("pro", 10_000, 10_000);

        await ReleaseAsync(evt.FileId);
        await ReleaseAsync(evt.FileId);

        Assert.Equal(600, limit.ReservedBytes);
        Assert.Single(_bus.Published.OfType<ScanFileCommand>());
    }

    [Fact]
    public async Task A_policy_tightened_while_waiting_does_not_discard_the_result()
    {
        var limit = SeedLimit(maxBytes: 100);
        var evt = Evt("signature", "Signature", "Signatures");
        await SaveAsync(evt);
        limit.ApplyPlan("pro", 10_000, 10_000);

        await ReleaseAsync(evt.FileId, new FakeUploadPolicyResolver { MaxFileSizeOverride = 10 });

        Assert.NotNull(await _files.GetAsync(_tenantId, evt.FileId, default));
    }

    [Fact]
    public async Task Recordings_wait_for_a_limited_time_and_up_to_the_office_cap()
    {
        SeedLimit(maxBytes: 100);
        var platform = FakeStoragePlatformSettingsProvider.With(
            (nameof(StoragePlatformSettings.HeldRecordingMaxBytes), 1_000L),
            (nameof(StoragePlatformSettings.HeldRecordingRetentionDays), 7)
        );
        var first = Evt("communication", "Communication", "Recordings", "meeting.mp4", "video/mp4");
        var second = Evt("communication", "Communication", "Recordings", "other.mp4", "video/mp4");

        await SaveAsync(first, platform);
        await SaveAsync(second, platform);

        Assert.Equal(Now.AddDays(7), Assert.Single(_held.Held).ExpiresAtUtc);
        Assert.Equal(second.FileId, Assert.Single(_bus.Published.OfType<FileSaveRejectedIntegrationEvent>()).FileId);
    }

    [Theory]
    [InlineData("signature", FolderType.Signatures, true)]
    [InlineData("documents", FolderType.Invoices, true)]
    [InlineData("documents", FolderType.SaaSReceipts, true)]
    [InlineData("communication", FolderType.Recordings, true)]
    [InlineData("communication", FolderType.RecordingTracks, true)]
    [InlineData("communication", FolderType.Transcripts, true)]
    [InlineData("mobile", FolderType.VehiclePhotos, false)]
    [InlineData("tenant", FolderType.Documents, false)]
    public void Only_what_nobody_can_upload_again_is_protected(string service, FolderType folder, bool expected) =>
        Assert.Equal(expected, HeldFilePolicy.IsProtected(service, folder));

    [Fact]
    public async Task A_service_sees_the_file_as_awaiting_space_and_a_person_does_not_see_it()
    {
        SeedLimit(maxBytes: 100);
        var evt = Evt("signature", "Signature", "Signatures");
        await SaveAsync(evt);

        var service = await GetAsync(evt.FileId, new StorageActorScope(false, null) { IsService = true });
        var person = await GetAsync(evt.FileId, new StorageActorScope(false, null));

        Assert.Equal(FileStatus.AwaitingSpace, service.Value.Status);
        Assert.Equal(FileErrors.NotFound, person.Error);
    }

    private Task<BuildingBlocks.Results.Result<TaxVision.CloudStorage.Application.Files.FileResponse>> GetAsync(
        Guid fileId,
        StorageActorScope scope
    ) => GetFileHandler.Handle(new GetFileQuery(_tenantId, scope, fileId), _files, _held, default);

    private TenantStorageLimit SeedLimit(long maxBytes)
    {
        var limit = TenantStorageLimit.Create(_tenantId, "starter", maxBytes, 1_000_000);
        _limits.Seed(limit);
        return limit;
    }

    private SaveFileRequestedIntegrationEvent Evt(
        string service,
        string ownerType,
        string folderType,
        string name = "result.pdf",
        string contentType = "application/pdf"
    )
    {
        var fileId = Guid.NewGuid();
        return new SaveFileRequestedIntegrationEvent
        {
            TenantId = _tenantId,
            FileId = fileId,
            RequestingService = service,
            SourceBucket = _options.TempBucket,
            SourceObjectKey = $"{service}/{fileId:N}/{name}",
            ActorId = Guid.NewGuid(),
            OwnerType = ownerType,
            OwnerId = Guid.NewGuid(),
            FolderType = folderType,
            TaxYear = 2026,
            OriginalName = name,
            ContentType = contentType,
            SizeBytes = 600,
            CorrelationId = "corr-1",
        };
    }

    private Task SaveAsync(
        SaveFileRequestedIntegrationEvent evt,
        FakeStoragePlatformSettingsProvider? platform = null
    ) =>
        SaveFileFromSourceHandler.Handle(
            evt,
            _files,
            _limits,
            _reservations,
            _audit,
            new DefaultObjectKeyBuilder(),
            _storage,
            new SystemFolderProvisioner(new FakeFolderRepository()),
            Options.Create(_options),
            new FakeUploadPolicyResolver(),
            _held.Keeper(_storage, platform, new FakeSystemClock(Now)),
            new FakeSystemClock(Now),
            new FakeUnitOfWork(),
            _bus,
            new FixedCorrelation(),
            NullLogger<SaveFileRequestedIntegrationEvent>.Instance,
            default
        );

    private Task ReleaseAsync(Guid fileId, FakeUploadPolicyResolver? policies = null) =>
        ReleaseHeldFileHandler.Handle(
            new ReleaseHeldFileCommand(_tenantId, fileId),
            _files,
            _limits,
            _reservations,
            _audit,
            new DefaultObjectKeyBuilder(),
            _storage,
            new SystemFolderProvisioner(new FakeFolderRepository()),
            Options.Create(_options),
            policies ?? new FakeUploadPolicyResolver(),
            _held.Keeper(_storage),
            new FakeSystemClock(Now),
            new FakeUnitOfWork(),
            _bus,
            new FixedCorrelation(),
            NullLogger<SaveFileRequestedIntegrationEvent>.Instance,
            default
        );

    private sealed class FixedCorrelation : BuildingBlocks.Common.ICorrelationContext
    {
        public string CorrelationId => "corr-1";

        public void Set(string correlationId) { }

        public IDisposable Push(string correlationId) => new MemoryStream();
    }
}
