using BuildingBlocks.Common;
using BuildingBlocks.Messaging.CloudStorageIntegrationEvents;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TaxVision.CloudStorage.Application.Configuration;
using TaxVision.CloudStorage.Application.Files.Commands;
using TaxVision.CloudStorage.Application.Folders;
using TaxVision.CloudStorage.Domain.Files;
using TaxVision.CloudStorage.Domain.Folders;
using TaxVision.CloudStorage.Domain.Quotas;
using TaxVision.CloudStorage.Infrastructure.Storage;

namespace TaxVision.CloudStorage.Tests.Application;

/// <summary>Fase D0 — SaveFileFromSourceHandler: reemplaza el HTTP+M2M initiate/PUT/complete para servicios de negocio.</summary>
public sealed class SaveFileFromSourceHandlerTests
{
    private sealed class FakeCorrelationContext : ICorrelationContext
    {
        public string CorrelationId { get; private set; } = "corr-1";

        public void Set(string correlationId) => CorrelationId = correlationId;

        public IDisposable Push(string correlationId)
        {
            CorrelationId = correlationId;
            return new NoopScope();
        }

        private sealed class NoopScope : IDisposable
        {
            public void Dispose() { }
        }
    }

    private static SaveFileRequestedIntegrationEvent Evt(Guid tenantId, Guid fileId, Action<Builder>? configure = null)
    {
        var builder = new Builder(tenantId, fileId);
        configure?.Invoke(builder);
        return builder.Build();
    }

    private sealed class Builder(Guid tenantId, Guid fileId)
    {
        public string OwnerType { get; set; } = "Signature";
        public Guid? OwnerId { get; set; } = Guid.NewGuid();
        public string FolderType { get; set; } = "Signatures";
        public int? TaxYear { get; set; } = 2026;
        public string OriginalName { get; set; } = "signed-report.pdf";
        public string ContentType { get; set; } = "application/pdf";
        public long SizeBytes { get; set; } = 1024;

        public SaveFileRequestedIntegrationEvent Build() =>
            new()
            {
                TenantId = tenantId,
                FileId = fileId,
                RequestingService = "signature",
                SourceBucket = "taxvision-temp",
                SourceObjectKey = $"signature/{fileId:N}/signed-report.pdf",
                ActorId = Guid.NewGuid(),
                OwnerType = OwnerType,
                OwnerId = OwnerId,
                FolderType = FolderType,
                TaxYear = TaxYear,
                OriginalName = OriginalName,
                ContentType = ContentType,
                SizeBytes = SizeBytes,
                CorrelationId = "corr-1",
            };
    }

    private static IOptions<CloudStorageOptions> DefaultOptions() =>
        Microsoft.Extensions.Options.Options.Create(new CloudStorageOptions());

    [Theory]
    [InlineData("taxvision-storage", "Invalid")]
    [InlineData("taxvision-storage", "Signature")]
    [InlineData("taxvision-quarantine", "Invalid")]
    public async Task External_upload_request_cannot_access_an_object_outside_the_temp_bucket(
        string bucket,
        string ownerType
    )
    {
        var tenantId = Guid.NewGuid();
        var fileId = Guid.NewGuid();
        var storage = new FakeObjectStorage { SizeToReturn = 1024 };
        var bus = new FakeMessageBus();
        var evt = Evt(tenantId, fileId, b => b.OwnerType = ownerType) with
        {
            SourceBucket = bucket,
            SourceObjectKey = "another-tenant/private.pdf",
        };

        await HandleAsync(evt, Limit(tenantId), storage, bus);

        Assert.Empty(storage.Deleted);
        Assert.Empty(storage.Copied);
        Assert.Equal(
            "InvalidSourceBucket",
            Assert.Single(bus.Published.OfType<FileSaveRejectedIntegrationEvent>()).Reason
        );
    }

    [Fact]
    public async Task Valid_event_registers_the_file_copies_it_and_triggers_the_scan()
    {
        var tenantId = Guid.NewGuid();
        var fileId = Guid.NewGuid();
        var files = new FakeFileObjectRepository();
        var limits = new FakeStorageLimitRepository();
        limits.Seed(TenantStorageLimit.Create(tenantId, "starter", maxBytes: 1_000_000, maxFileSizeBytes: 1_000_000));
        var audit = new FakeStorageAuditRepository();
        var storage = new FakeObjectStorage { SizeToReturn = 1024 };
        var unitOfWork = new FakeUnitOfWork();
        var bus = new FakeMessageBus();
        var evt = Evt(tenantId, fileId);

        await SaveFileFromSourceHandler.Handle(
            evt,
            files,
            limits,
            new FakeStorageReservationRepository(),
            audit,
            new DefaultObjectKeyBuilder(),
            storage,
            new SystemFolderProvisioner(new FakeFolderRepository()),
            DefaultOptions(),
            new FakeUploadPolicyResolver(),
            Keeper(),
            new FakeSystemClock(DateTime.UtcNow),
            unitOfWork,
            bus,
            new FakeCorrelationContext(),
            NullLogger<SaveFileRequestedIntegrationEvent>.Instance,
            CancellationToken.None
        );

        var registered = await files.GetAsync(tenantId, fileId, CancellationToken.None);
        Assert.NotNull(registered);
        Assert.Equal(FileStatus.PendingScan, registered!.Status);
        Assert.Single(
            storage.Copied,
            copy => copy.SourceBucket == evt.SourceBucket && copy.SourceObjectKey == evt.SourceObjectKey
        );
        Assert.Single(
            storage.Deleted,
            deleted => deleted.Bucket == evt.SourceBucket && deleted.ObjectKey == evt.SourceObjectKey
        );
        Assert.Single(audit.Logs, log => log.Action == "upload.from-source" && log.Details == "service=signature");
        Assert.Single(bus.Published.OfType<ScanFileCommand>(), cmd => cmd.FileId == fileId);
        // Uno decide la reserva, antes de mover el objeto; el otro cierra el registro.
        Assert.Equal(2, unitOfWork.SaveChangesCallCount);
    }

    [Fact]
    public async Task The_saving_service_is_recorded_and_no_source_is_declared_without_fields()
    {
        var tenantId = Guid.NewGuid();
        var fileId = Guid.NewGuid();
        var files = new FakeFileObjectRepository();

        await HandleAsync(
            Evt(tenantId, fileId),
            Limit(tenantId),
            new FakeObjectStorage { SizeToReturn = 1024 },
            files: files
        );

        var stored = await files.GetAsync(tenantId, fileId, CancellationToken.None);
        Assert.Equal("signature", stored!.SourceService);
        Assert.Null(stored.SourceResourceType);
        Assert.Null(stored.SourceRole);
    }

    [Fact]
    public async Task A_save_with_source_fields_leaves_the_file_declared()
    {
        var tenantId = Guid.NewGuid();
        var fileId = Guid.NewGuid();
        var requestId = Guid.NewGuid();
        var customerId = Guid.NewGuid();
        var files = new FakeFileObjectRepository();
        var evt = Evt(tenantId, fileId) with
        {
            SourceResourceType = "signature_request",
            SourceResourceId = requestId,
            SourceRole = "sealed_master",
            RelatedCustomerId = customerId,
        };

        await HandleAsync(evt, Limit(tenantId), new FakeObjectStorage { SizeToReturn = 1024 }, files: files);

        var stored = await files.GetAsync(tenantId, fileId, CancellationToken.None);
        Assert.Equal("signature_request", stored!.SourceResourceType);
        Assert.Equal(requestId, stored.SourceResourceId);
        Assert.Equal("sealed_master", stored.SourceRole);
        Assert.Equal(customerId, stored.RelatedCustomerId);
    }

    [Fact]
    public async Task Vehicle_photo_is_saved_with_its_declared_source_and_no_system_folder()
    {
        var tenantId = Guid.NewGuid();
        var fileId = Guid.NewGuid();
        var (customerId, vehicleId) = (Guid.NewGuid(), Guid.NewGuid());
        var files = new FakeFileObjectRepository();

        await HandleAsync(
            VehiclePhoto(tenantId, fileId, customerId, vehicleId),
            Limit(tenantId),
            new FakeObjectStorage { SizeToReturn = 2048 },
            files: files
        );

        var stored = await files.GetAsync(tenantId, fileId, CancellationToken.None);
        Assert.NotNull(stored);
        Assert.Equal(FolderType.VehiclePhotos, stored!.FolderType);
        Assert.Equal("vehicle", stored.SourceResourceType);
        Assert.Equal(vehicleId, stored.SourceResourceId);
        Assert.Equal("photo", stored.SourceRole);
        Assert.Equal(customerId, stored.RelatedCustomerId);
        Assert.Null(stored.FolderId);
        Assert.Contains("/vehicle-photos/", stored.ObjectKey, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("vehicle.gif", "image/gif", 2048)]
    [InlineData("vehicle.webp", "image/webp", 9L * 1024 * 1024)]
    public async Task Vehicle_photo_with_another_extension_or_over_the_folder_limit_is_rejected_by_policy(
        string name,
        string contentType,
        long size
    )
    {
        var tenantId = Guid.NewGuid();
        var fileId = Guid.NewGuid();
        var bus = new FakeMessageBus();
        var evt = VehiclePhoto(tenantId, fileId, Guid.NewGuid(), Guid.NewGuid()) with
        {
            OriginalName = name,
            ContentType = contentType,
        };

        await HandleAsync(evt, Limit(tenantId), new FakeObjectStorage { SizeToReturn = size }, bus);

        var rejected = Assert.Single(bus.Published.OfType<FileSaveRejectedIntegrationEvent>());
        Assert.Equal("UploadPolicy", rejected.Reason);
    }

    private static SaveFileRequestedIntegrationEvent VehiclePhoto(
        Guid tenantId,
        Guid fileId,
        Guid customerId,
        Guid vehicleId
    ) =>
        Evt(
            tenantId,
            fileId,
            b =>
            {
                b.OwnerType = "Customer";
                b.OwnerId = customerId;
                b.FolderType = "VehiclePhotos";
                b.TaxYear = null;
                b.OriginalName = "vehicle-ABC-1.webp";
                b.ContentType = "image/webp";
            }
        ) with
        {
            RequestingService = "mobile",
            SourceObjectKey = $"mobile/vehicle-photos/{tenantId:N}/{fileId:N}.webp",
            SourceResourceType = "vehicle",
            SourceResourceId = vehicleId,
            SourceRole = "photo",
        };

    [Fact]
    public async Task An_unknown_source_pair_still_saves_the_file_undeclared()
    {
        var tenantId = Guid.NewGuid();
        var fileId = Guid.NewGuid();
        var files = new FakeFileObjectRepository();
        var evt = Evt(tenantId, fileId) with
        {
            SourceResourceType = "signature_request",
            SourceResourceId = Guid.NewGuid(),
            SourceRole = "invoice_pdf",
        };

        await HandleAsync(evt, Limit(tenantId), new FakeObjectStorage { SizeToReturn = 1024 }, files: files);

        var stored = await files.GetAsync(tenantId, fileId, CancellationToken.None);
        Assert.NotNull(stored);
        Assert.Null(stored!.SourceResourceType);
    }

    /// <summary>
    /// El recibo de la suscripción llegaba de Documents y CloudStorage lo tiraba: su dueño y su carpeta no
    /// existían en los enums, así que el PDF se generaba y se perdía en silencio, y la columna "Receipt"
    /// del Account quedaba siempre vacía. Encontrado probando una compra de asientos de punta a punta.
    /// </summary>
    [Fact]
    public async Task A_subscription_receipt_is_stored_and_stays_out_of_the_document_manager()
    {
        var tenantId = Guid.NewGuid();
        var fileId = Guid.NewGuid();
        var files = new FakeFileObjectRepository();
        var limits = new FakeStorageLimitRepository();
        limits.Seed(TenantStorageLimit.Create(tenantId, "starter", maxBytes: 1_000_000, maxFileSizeBytes: 1_000_000));
        var folders = new FakeFolderRepository();
        var evt = Evt(
            tenantId,
            fileId,
            builder =>
            {
                builder.OwnerType = "SaaSPayment";
                builder.FolderType = "SaaSReceipts";
                builder.OriginalName = "receipt.pdf";
                builder.TaxYear = null;
            }
        );

        await SaveFileFromSourceHandler.Handle(
            evt,
            files,
            limits,
            new FakeStorageReservationRepository(),
            new FakeStorageAuditRepository(),
            new DefaultObjectKeyBuilder(),
            new FakeObjectStorage { SizeToReturn = 1024 },
            new SystemFolderProvisioner(folders),
            DefaultOptions(),
            new FakeUploadPolicyResolver(),
            Keeper(),
            new FakeSystemClock(DateTime.UtcNow),
            new FakeUnitOfWork(),
            new FakeMessageBus(),
            new FakeCorrelationContext(),
            NullLogger<SaveFileRequestedIntegrationEvent>.Instance,
            CancellationToken.None
        );

        var stored = await files.GetAsync(tenantId, fileId, CancellationToken.None);
        Assert.NotNull(stored);
        Assert.Equal(FileStatus.PendingScan, stored!.Status);
        // Carpeta interna: no se mezcla con los recibos de clientes del gestor documental.
        Assert.Null(stored.FolderId);
        Assert.False(SystemFolderCatalog.IsNavigable(FolderType.SaaSReceipts));
    }

    /// <summary>El tope por archivo del plan no decide si una oficina puede recibir su propio recibo.</summary>
    [Fact]
    public void A_subscription_receipt_is_a_system_upload_so_the_plan_does_not_narrow_it()
    {
        var policy = TaxVision.CloudStorage.Domain.FileTypes.EffectiveUploadPolicyCalculator.Calculate(
            TestFilePolicyCatalog.Folder(FolderType.SaaSReceipts),
            TestFilePolicyCatalog.FileTypes(),
            new TaxVision.CloudStorage.Domain.FileTypes.PlanFileAllowance(new HashSet<string>(), 1),
            null,
            null
        );

        Assert.Contains(".pdf", policy.AllowedExtensions);
        Assert.Contains("application/pdf", policy.AllowedContentTypes);
    }

    /// <summary>F7: el recorder guarda cada pista de audio en RecordingTracks; queda en raíz, fuera del explorador.</summary>
    [Fact]
    public async Task A_recorder_audio_track_is_registered_in_RecordingTracks_at_root()
    {
        var tenantId = Guid.NewGuid();
        var fileId = Guid.NewGuid();
        var files = new FakeFileObjectRepository();
        var limits = new FakeStorageLimitRepository();
        limits.Seed(TenantStorageLimit.Create(tenantId, "starter", maxBytes: 1_000_000, maxFileSizeBytes: 1_000_000));
        var evt = Evt(
            tenantId,
            fileId,
            builder =>
            {
                builder.OwnerType = "Communication";
                builder.FolderType = "RecordingTracks";
                builder.OriginalName = "Track_user_track.webm";
                builder.ContentType = "audio/webm";
                builder.TaxYear = null;
            }
        );

        await SaveFileFromSourceHandler.Handle(
            evt,
            files,
            limits,
            new FakeStorageReservationRepository(),
            new FakeStorageAuditRepository(),
            new DefaultObjectKeyBuilder(),
            new FakeObjectStorage { SizeToReturn = 1024 },
            new SystemFolderProvisioner(new FakeFolderRepository()),
            DefaultOptions(),
            new FakeUploadPolicyResolver(),
            Keeper(),
            new FakeSystemClock(DateTime.UtcNow),
            new FakeUnitOfWork(),
            new FakeMessageBus(),
            new FakeCorrelationContext(),
            NullLogger<SaveFileRequestedIntegrationEvent>.Instance,
            CancellationToken.None
        );

        var stored = await files.GetAsync(tenantId, fileId, CancellationToken.None);
        Assert.NotNull(stored);
        Assert.Equal(FolderType.RecordingTracks, stored!.FolderType);
        Assert.Equal(FileStatus.PendingScan, stored.Status);
        Assert.Null(stored.FolderId);
        Assert.Contains("/recording-tracks/", stored.ObjectKey, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Redelivery_of_an_already_registered_file_is_a_no_op()
    {
        var tenantId = Guid.NewGuid();
        var fileId = Guid.NewGuid();
        var files = new FakeFileObjectRepository();
        var key = ObjectKey
            .Create($"tenants/{tenantId:N}/signature/{Guid.NewGuid():N}/signatures/2026/{fileId:N}.pdf")
            .Value;
        var existing = FileObject
            .Register(
                fileId,
                tenantId,
                OwnerType.Signature,
                Guid.NewGuid(),
                FolderType.Signatures,
                2026,
                key,
                "signed-report.pdf",
                "application/pdf",
                1024,
                Guid.NewGuid(),
                DateTime.UtcNow,
                DateTime.UtcNow
            )
            .Value;
        files.Seed(existing);
        var limits = new FakeStorageLimitRepository();
        var storage = new FakeObjectStorage { SizeToReturn = 1024 };
        var unitOfWork = new FakeUnitOfWork();
        var bus = new FakeMessageBus();

        await SaveFileFromSourceHandler.Handle(
            Evt(tenantId, fileId),
            files,
            limits,
            new FakeStorageReservationRepository(),
            new FakeStorageAuditRepository(),
            new DefaultObjectKeyBuilder(),
            storage,
            new SystemFolderProvisioner(new FakeFolderRepository()),
            DefaultOptions(),
            new FakeUploadPolicyResolver(),
            Keeper(),
            new FakeSystemClock(DateTime.UtcNow),
            unitOfWork,
            bus,
            new FakeCorrelationContext(),
            NullLogger<SaveFileRequestedIntegrationEvent>.Instance,
            CancellationToken.None
        );

        Assert.Empty(storage.Copied);
        Assert.Empty(bus.Published);
        Assert.Equal(0, unitOfWork.SaveChangesCallCount);
    }

    [Fact]
    public async Task Invalid_OwnerType_is_rejected_without_touching_quota_or_storage()
    {
        var tenantId = Guid.NewGuid();
        var fileId = Guid.NewGuid();
        var limits = new FakeStorageLimitRepository();
        limits.Seed(TenantStorageLimit.Create(tenantId, "starter", maxBytes: 1_000_000, maxFileSizeBytes: 1_000_000));
        var storage = new FakeObjectStorage { SizeToReturn = 1024 };
        var unitOfWork = new FakeUnitOfWork();
        var bus = new FakeMessageBus();

        await SaveFileFromSourceHandler.Handle(
            Evt(tenantId, fileId, b => b.OwnerType = "NotARealOwnerType"),
            new FakeFileObjectRepository(),
            limits,
            new FakeStorageReservationRepository(),
            new FakeStorageAuditRepository(),
            new DefaultObjectKeyBuilder(),
            storage,
            new SystemFolderProvisioner(new FakeFolderRepository()),
            DefaultOptions(),
            new FakeUploadPolicyResolver(),
            Keeper(),
            new FakeSystemClock(DateTime.UtcNow),
            unitOfWork,
            bus,
            new FakeCorrelationContext(),
            NullLogger<SaveFileRequestedIntegrationEvent>.Instance,
            CancellationToken.None
        );

        Assert.Empty(storage.Copied);
        AssertRejected(bus, unitOfWork, fileId, "InvalidOwnerOrFolder");
    }

    [Fact]
    public async Task Missing_quota_provisioning_throws_so_wolverine_retries_instead_of_dropping_silently()
    {
        // Bug real de produccion: el primer upload de un tenant nuevo (ej. su logo) puede llegar antes
        // de que el fanout Tenant -> Subscription -> CloudStorage termine de provisionar
        // TenantStorageLimits — esa carrera es transitoria, no un dato invalido permanente (a diferencia
        // de Invalid_OwnerType_is_dropped_without_touching_quota_or_storage arriba), asi que debe
        // reintentar (RetryWithCooldown de Program.cs) y eventualmente caer a dead-letter si persiste,
        // en vez de perderse en silencio como pasaba antes de este fix.
        var tenantId = Guid.NewGuid();
        var storage = new FakeObjectStorage { SizeToReturn = 1024 };
        var unitOfWork = new FakeUnitOfWork();

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            SaveFileFromSourceHandler.Handle(
                Evt(tenantId, Guid.NewGuid()),
                new FakeFileObjectRepository(),
                new FakeStorageLimitRepository(),
                new FakeStorageReservationRepository(), // sin seed => sin cuota provisionada
                new FakeStorageAuditRepository(),
                new DefaultObjectKeyBuilder(),
                storage,
                new SystemFolderProvisioner(new FakeFolderRepository()),
                DefaultOptions(),
                new FakeUploadPolicyResolver(),
                Keeper(),
                new FakeSystemClock(DateTime.UtcNow),
                unitOfWork,
                new FakeMessageBus(),
                new FakeCorrelationContext(),
                NullLogger<SaveFileRequestedIntegrationEvent>.Instance,
                CancellationToken.None
            )
        );

        Assert.Empty(storage.Copied);
        Assert.Equal(0, unitOfWork.SaveChangesCallCount);
    }

    [Fact]
    public async Task Extension_rejected_by_the_upload_policy_is_rejected_and_releases_nothing()
    {
        var tenantId = Guid.NewGuid();
        var fileId = Guid.NewGuid();
        var bus = new FakeMessageBus();
        var limit = TenantStorageLimit.Create(tenantId, "starter", maxBytes: 1_000_000, maxFileSizeBytes: 1_000_000);
        var limits = new FakeStorageLimitRepository();
        limits.Seed(limit);
        var storage = new FakeObjectStorage { SizeToReturn = 1024 };
        var unitOfWork = new FakeUnitOfWork();

        await SaveFileFromSourceHandler.Handle(
            Evt(
                tenantId,
                fileId,
                b =>
                {
                    b.OriginalName = "malware.exe";
                    b.ContentType = "application/octet-stream";
                }
            ),
            new FakeFileObjectRepository(),
            limits,
            new FakeStorageReservationRepository(),
            new FakeStorageAuditRepository(),
            new DefaultObjectKeyBuilder(),
            storage,
            new SystemFolderProvisioner(new FakeFolderRepository()),
            DefaultOptions(),
            new FakeUploadPolicyResolver(),
            Keeper(),
            new FakeSystemClock(DateTime.UtcNow),
            unitOfWork,
            bus,
            new FakeCorrelationContext(),
            NullLogger<SaveFileRequestedIntegrationEvent>.Instance,
            CancellationToken.None
        );

        Assert.Empty(storage.Copied);
        AssertRejected(bus, unitOfWork, fileId, "UploadPolicy");
        Assert.Equal(0, limit.ReservedBytes);
    }

    [Fact]
    public async Task A_signed_document_without_space_is_never_discarded()
    {
        var tenantId = Guid.NewGuid();
        var fileId = Guid.NewGuid();
        var bus = new FakeMessageBus();
        var storage = new FakeObjectStorage { SizeToReturn = 10_000 };
        var limit = TenantStorageLimit.Create(tenantId, "starter", maxBytes: 100, maxFileSizeBytes: 1_000_000);

        await HandleAsync(Evt(tenantId, fileId), limit, storage, bus);

        Assert.Empty(storage.Deleted);
        Assert.Empty(bus.Published.OfType<FileSaveRejectedIntegrationEvent>());
    }

    [Fact]
    public async Task Quota_exceeded_is_rejected()
    {
        var tenantId = Guid.NewGuid();
        var fileId = Guid.NewGuid();
        var bus = new FakeMessageBus();
        var limits = new FakeStorageLimitRepository();
        limits.Seed(TenantStorageLimit.Create(tenantId, "starter", maxBytes: 100, maxFileSizeBytes: 1_000_000));
        var storage = new FakeObjectStorage { SizeToReturn = 10_000 };
        var unitOfWork = new FakeUnitOfWork();

        await SaveFileFromSourceHandler.Handle(
            Unprotected(Evt(tenantId, fileId, b => b.SizeBytes = 10_000)),
            new FakeFileObjectRepository(),
            limits,
            new FakeStorageReservationRepository(),
            new FakeStorageAuditRepository(),
            new DefaultObjectKeyBuilder(),
            storage,
            new SystemFolderProvisioner(new FakeFolderRepository()),
            DefaultOptions(),
            new FakeUploadPolicyResolver(),
            Keeper(),
            new FakeSystemClock(DateTime.UtcNow),
            unitOfWork,
            bus,
            new FakeCorrelationContext(),
            NullLogger<SaveFileRequestedIntegrationEvent>.Instance,
            CancellationToken.None
        );

        Assert.Empty(storage.Copied);
        AssertRejected(bus, unitOfWork, fileId, "StorageQuota.Exceeded", "tenant");
    }

    [Fact]
    public async Task Empty_file_is_rejected_as_empty_not_as_too_large()
    {
        // MNT-01 E-291: un transcript sin voz llegaba con 0 bytes y Reserve() lo rechazaba como
        // "FileTooLarge", sin que el productor se enterara (seguia apuntando a un archivo inexistente).
        var tenantId = Guid.NewGuid();
        var fileId = Guid.NewGuid();
        var limits = new FakeStorageLimitRepository();
        limits.Seed(TenantStorageLimit.Create(tenantId, "starter", maxBytes: 1_000_000, maxFileSizeBytes: 1_000_000));
        var storage = new FakeObjectStorage { SizeToReturn = 0 };
        var unitOfWork = new FakeUnitOfWork();
        var bus = new FakeMessageBus();

        await SaveFileFromSourceHandler.Handle(
            Evt(tenantId, fileId, b => b.SizeBytes = 0),
            new FakeFileObjectRepository(),
            limits,
            new FakeStorageReservationRepository(),
            new FakeStorageAuditRepository(),
            new DefaultObjectKeyBuilder(),
            storage,
            new SystemFolderProvisioner(new FakeFolderRepository()),
            DefaultOptions(),
            new FakeUploadPolicyResolver(),
            Keeper(),
            new FakeSystemClock(DateTime.UtcNow),
            unitOfWork,
            bus,
            new FakeCorrelationContext(),
            NullLogger<SaveFileRequestedIntegrationEvent>.Instance,
            CancellationToken.None
        );

        Assert.Empty(storage.Copied);
        AssertRejected(bus, unitOfWork, fileId, "EmptyFile");
    }

    /// <summary>El servicio que pidio el guardado se entera del rechazo (y queda auditado).</summary>
    private static void AssertRejected(
        FakeMessageBus bus,
        FakeUnitOfWork unitOfWork,
        Guid fileId,
        string reason,
        string service = "signature"
    )
    {
        var rejected = Assert.Single(bus.Published.OfType<FileSaveRejectedIntegrationEvent>());
        Assert.Equal(fileId, rejected.FileId);
        Assert.Equal(reason, rejected.Reason);
        Assert.Equal(service, rejected.RequestingService);
        Assert.Equal(1, unitOfWork.SaveChangesCallCount);
    }

    // ===== Fase 2: auto-colocacion en carpeta de sistema (M2M) =====

    [Fact]
    public async Task Navigable_folder_type_places_the_file_in_its_system_folder()
    {
        var tenantId = Guid.NewGuid();
        var fileId = Guid.NewGuid();
        var ownerId = Guid.NewGuid();
        var files = new FakeFileObjectRepository();
        var limits = new FakeStorageLimitRepository();
        limits.Seed(TenantStorageLimit.Create(tenantId, "starter", maxBytes: 1_000_000, maxFileSizeBytes: 1_000_000));
        var folders = new FakeFolderRepository();

        await SaveFileFromSourceHandler.Handle(
            Evt(
                tenantId,
                fileId,
                b =>
                {
                    b.OwnerType = "Customer";
                    b.OwnerId = ownerId;
                    b.FolderType = "Documents";
                    b.OriginalName = "1040.pdf";
                }
            ),
            files,
            limits,
            new FakeStorageReservationRepository(),
            new FakeStorageAuditRepository(),
            new DefaultObjectKeyBuilder(),
            new FakeObjectStorage { SizeToReturn = 1024 },
            new SystemFolderProvisioner(folders),
            DefaultOptions(),
            new FakeUploadPolicyResolver(),
            Keeper(),
            new FakeSystemClock(DateTime.UtcNow),
            new FakeUnitOfWork(),
            new FakeMessageBus(),
            new FakeCorrelationContext(),
            NullLogger<SaveFileRequestedIntegrationEvent>.Instance,
            CancellationToken.None
        );

        var folder = await folders.GetByOwnerAndCategoryAsync(
            tenantId,
            OwnerType.Customer,
            ownerId,
            "sys.documents",
            CancellationToken.None
        );
        Assert.NotNull(folder);
        Assert.Equal("Documents", folder!.Name);
        var registered = await files.GetAsync(tenantId, fileId, CancellationToken.None);
        Assert.Equal(folder.Id, registered!.FolderId);
    }

    [Fact]
    public async Task Internal_folder_type_leaves_the_file_at_root()
    {
        var tenantId = Guid.NewGuid();
        var fileId = Guid.NewGuid();
        var files = new FakeFileObjectRepository();
        var limits = new FakeStorageLimitRepository();
        limits.Seed(TenantStorageLimit.Create(tenantId, "starter", maxBytes: 1_000_000, maxFileSizeBytes: 1_000_000));
        var folders = new FakeFolderRepository();

        await SaveFileFromSourceHandler.Handle(
            Evt(
                tenantId,
                fileId,
                b =>
                {
                    b.OwnerType = "Tenant";
                    b.OwnerId = null;
                    b.FolderType = "Branding";
                    b.OriginalName = "logo.png";
                    b.ContentType = "image/png";
                }
            ),
            files,
            limits,
            new FakeStorageReservationRepository(),
            new FakeStorageAuditRepository(),
            new DefaultObjectKeyBuilder(),
            new FakeObjectStorage { SizeToReturn = 1024 },
            new SystemFolderProvisioner(folders),
            DefaultOptions(),
            new FakeUploadPolicyResolver(),
            Keeper(),
            new FakeSystemClock(DateTime.UtcNow),
            new FakeUnitOfWork(),
            new FakeMessageBus(),
            new FakeCorrelationContext(),
            NullLogger<SaveFileRequestedIntegrationEvent>.Instance,
            CancellationToken.None
        );

        var registered = await files.GetAsync(tenantId, fileId, CancellationToken.None);
        Assert.Null(registered!.FolderId);
    }

    [Fact]
    public async Task Flag_off_leaves_even_navigable_types_at_root()
    {
        var tenantId = Guid.NewGuid();
        var fileId = Guid.NewGuid();
        var files = new FakeFileObjectRepository();
        var limits = new FakeStorageLimitRepository();
        limits.Seed(TenantStorageLimit.Create(tenantId, "starter", maxBytes: 1_000_000, maxFileSizeBytes: 1_000_000));
        var folders = new FakeFolderRepository();
        var options = Microsoft.Extensions.Options.Options.Create(
            new CloudStorageOptions { AutoSystemFolders = false }
        );

        await SaveFileFromSourceHandler.Handle(
            Evt(tenantId, fileId, b => b.FolderType = "Signatures"),
            files,
            limits,
            new FakeStorageReservationRepository(),
            new FakeStorageAuditRepository(),
            new DefaultObjectKeyBuilder(),
            new FakeObjectStorage { SizeToReturn = 1024 },
            new SystemFolderProvisioner(folders),
            options,
            new FakeUploadPolicyResolver(),
            Keeper(),
            new FakeSystemClock(DateTime.UtcNow),
            new FakeUnitOfWork(),
            new FakeMessageBus(),
            new FakeCorrelationContext(),
            NullLogger<SaveFileRequestedIntegrationEvent>.Instance,
            CancellationToken.None
        );

        var registered = await files.GetAsync(tenantId, fileId, CancellationToken.None);
        Assert.Null(registered!.FolderId);
    }

    [Fact]
    public async Task Handle_QuotaConflictOnSave_PublishesFileSaveRejected()
    {
        var tenantId = Guid.NewGuid();
        var fileId = Guid.NewGuid();
        var files = new FakeFileObjectRepository();
        var limits = new FakeStorageLimitRepository();
        var limit = TenantStorageLimit.Create(tenantId, "starter", maxBytes: 1_000_000, maxFileSizeBytes: 1_000_000);
        limits.Seed(limit);
        var audit = new FakeStorageAuditRepository();
        var storage = new FakeObjectStorage { SizeToReturn = 1024 };
        var bus = new FakeMessageBus();
        var evt = Unprotected(Evt(tenantId, fileId));

        await SaveFileFromSourceHandler.Handle(
            evt,
            files,
            limits,
            new FakeStorageReservationRepository(),
            audit,
            new DefaultObjectKeyBuilder(),
            storage,
            new SystemFolderProvisioner(new FakeFolderRepository()),
            DefaultOptions(),
            new FakeUploadPolicyResolver(),
            Keeper(),
            new FakeSystemClock(DateTime.UtcNow),
            new QuotaConflictUnitOfWork(),
            bus,
            new FakeCorrelationContext(),
            NullLogger<SaveFileRequestedIntegrationEvent>.Instance,
            CancellationToken.None
        );

        var rejected = Assert.Single(bus.Published.OfType<FileSaveRejectedIntegrationEvent>());
        Assert.Equal("StorageQuota.Exceeded", rejected.Reason);
        Assert.Empty(bus.Published.OfType<ScanFileCommand>());
        // La reserva perdida no queda pendiente; no se copió nada y el rechazo limpia el origen (CST-12).
        Assert.Null(await files.GetAsync(tenantId, fileId, CancellationToken.None));
        Assert.Equal(0, limit.ReservedBytes);
        Assert.Empty(storage.Copied);
        Assert.Equal((evt.SourceBucket, evt.SourceObjectKey), Assert.Single(storage.Deleted));
    }

    [Fact]
    public async Task Handle_DeclaredSizeSmallerThanObject_ReservesRealSize()
    {
        const long realSize = 5L * 1024 * 1024;
        var tenantId = Guid.NewGuid();
        var fileId = Guid.NewGuid();
        var limit = Limit(tenantId);
        var files = new FakeFileObjectRepository();

        await HandleAsync(
            Evt(tenantId, fileId, b => b.SizeBytes = 1024),
            limit,
            new FakeObjectStorage { SizeToReturn = realSize },
            files: files
        );

        Assert.Equal(realSize, limit.ReservedBytes);
        Assert.Equal(realSize, (await files.GetAsync(tenantId, fileId, CancellationToken.None))!.SizeBytes);
    }

    [Fact]
    public async Task Handle_RealSizeOverTheUploadPolicy_IsRejected()
    {
        var tenantId = Guid.NewGuid();
        var fileId = Guid.NewGuid();
        var limit = Limit(tenantId);
        var storage = new FakeObjectStorage { SizeToReturn = 5000 };
        var bus = new FakeMessageBus();

        await HandleAsync(
            Evt(tenantId, fileId, b => b.SizeBytes = 1024),
            limit,
            storage,
            bus,
            policies: new FakeUploadPolicyResolver { MaxFileSizeOverride = 2048 }
        );

        Assert.Equal("UploadPolicy", Assert.Single(bus.Published.OfType<FileSaveRejectedIntegrationEvent>()).Reason);
        Assert.Equal(0, limit.ReservedBytes);
        Assert.Empty(storage.Copied);
    }

    [Fact]
    public async Task Handle_EmptyObjectDeclaredWithSize_IsRejectedAsEmpty()
    {
        var tenantId = Guid.NewGuid();
        var fileId = Guid.NewGuid();
        var bus = new FakeMessageBus();

        await HandleAsync(Evt(tenantId, fileId), Limit(tenantId), new FakeObjectStorage { SizeToReturn = 0 }, bus);

        Assert.Equal("EmptyFile", Assert.Single(bus.Published.OfType<FileSaveRejectedIntegrationEvent>()).Reason);
    }

    /// <summary>El intento anterior copió y borró el origen antes de que fallara el commit: se mide lo copiado.</summary>
    [Fact]
    public async Task Handle_RetryAfterTheCopy_MeasuresTheCopiedObject()
    {
        var tenantId = Guid.NewGuid();
        var fileId = Guid.NewGuid();
        var evt = Evt(tenantId, fileId);
        var key = new DefaultObjectKeyBuilder()
            .Build(fileId, tenantId, OwnerType.Signature, evt.OwnerId, FolderType.Signatures, 2026, evt.OriginalName)
            .Value.Value;
        var bucket = new CloudStorageOptions().TempBucket;
        var storage = new FakeObjectStorage();
        storage.Existing.Add((bucket, key));
        storage.ObjectSizes[(bucket, key)] = 4096;
        var limit = Limit(tenantId);

        await HandleAsync(evt, limit, storage);

        Assert.Equal(4096, limit.ReservedBytes);
        Assert.Empty(storage.Copied);
    }

    [Fact]
    public async Task Handle_Rejected_DeletesSourceObject()
    {
        var tenantId = Guid.NewGuid();
        var fileId = Guid.NewGuid();
        var evt = Evt(tenantId, fileId, b => b.OwnerType = "NotARealOwnerType");
        var storage = new FakeObjectStorage();

        await HandleAsync(evt, Limit(tenantId), storage);

        Assert.Equal((evt.SourceBucket, evt.SourceObjectKey), Assert.Single(storage.Deleted));
    }

    [Fact]
    public async Task Handle_SourceCannotBeDeleted_StillRejects()
    {
        var tenantId = Guid.NewGuid();
        var fileId = Guid.NewGuid();
        var bus = new FakeMessageBus();

        await HandleAsync(
            Evt(tenantId, fileId, b => b.OwnerType = "NotARealOwnerType"),
            Limit(tenantId),
            new FakeObjectStorage { ThrowOnDelete = true },
            bus
        );

        Assert.Single(bus.Published.OfType<FileSaveRejectedIntegrationEvent>());
    }

    private static TaxVision.CloudStorage.Application.Quotas.HeldFileKeeper Keeper() =>
        new FakeHeldFileRepository().Keeper();

    /// <summary>Un servicio cuyo original conserva el usuario: sin espacio se rechaza, no espera.</summary>
    private static SaveFileRequestedIntegrationEvent Unprotected(SaveFileRequestedIntegrationEvent evt) =>
        evt with
        {
            RequestingService = "tenant",
        };

    private static TenantStorageLimit Limit(Guid tenantId) =>
        TenantStorageLimit.Create(tenantId, "starter", maxBytes: 100_000_000, maxFileSizeBytes: 100_000_000);

    private static async Task HandleAsync(
        SaveFileRequestedIntegrationEvent evt,
        TenantStorageLimit limit,
        FakeObjectStorage storage,
        FakeMessageBus? bus = null,
        FakeFileObjectRepository? files = null,
        FakeUploadPolicyResolver? policies = null
    )
    {
        var limits = new FakeStorageLimitRepository();
        limits.Seed(limit);
        await SaveFileFromSourceHandler.Handle(
            evt,
            files ?? new FakeFileObjectRepository(),
            limits,
            new FakeStorageReservationRepository(),
            new FakeStorageAuditRepository(),
            new DefaultObjectKeyBuilder(),
            storage,
            new SystemFolderProvisioner(new FakeFolderRepository()),
            DefaultOptions(),
            policies ?? new FakeUploadPolicyResolver(),
            Keeper(),
            new FakeSystemClock(DateTime.UtcNow),
            new FakeUnitOfWork(),
            bus ?? new FakeMessageBus(),
            new FakeCorrelationContext(),
            NullLogger<SaveFileRequestedIntegrationEvent>.Instance,
            CancellationToken.None
        );
    }

    private sealed class QuotaConflictUnitOfWork : BuildingBlocks.Persistence.IUnitOfWork
    {
        private bool _thrown;

        public Task<int> SaveChangesAsync(CancellationToken ct = default)
        {
            if (_thrown)
                return Task.FromResult(1);
            _thrown = true;
            throw new BuildingBlocks.Results.ConflictException("StorageQuota.Exceeded", "Simulated quota race.");
        }
    }
}
