using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Results;
using BuildingBlocks.Tenancy;
using TaxVision.Tenant.Application.Brands.Commands;
using TaxVision.Tenant.Application.Platform;
using TaxVision.Tenant.Application.Tenants.Abstractions;
using TaxVision.Tenant.Domain.Enums;
using TaxVision.Tenant.Tests.TestSupport;

namespace TaxVision.Tenant.Tests.Application;

/// <summary>
/// V2-F2-L04: la marca de plataforma se audita cuando la cambia un operador (comando con sello). Los mismos handlers
/// los usa el TenantAdmin de cada oficina: sin sello no se registra nada.
/// </summary>
public sealed class TenantBrandOperatorAuditTests
{
    private readonly InMemoryBrandRepository _repo = new();
    private readonly RecordingMessageBus _bus = new();

    [Fact]
    public async Task Colors_record_operator_audit()
    {
        await ColorsAsync(OperatorStamps.Operator);

        var audit = OperatorStamps.SingleAudit(_bus.Published);
        Assert.Equal(TenantOperatorAudit.BrandColorsUpdated, audit.Action);
        Assert.Equal(PlatformTenant.Id, audit.TargetTenantId);
        Assert.Contains("#1E466B", audit.AfterJson);
    }

    [Fact]
    public async Task Office_actor_is_not_recorded()
    {
        await ColorsAsync(stamp: null);

        Assert.Empty(_bus.Published.OfType<PlatformOperatorActionRecordedIntegrationEvent>());
    }

    [Fact]
    public async Task Remove_records_operator_audit()
    {
        _repo.Seed(
            PlatformTenant.Id,
            BrandSurface.Crm,
            b => b.SetAssetPending(BrandAssetKey.Favicon, Guid.NewGuid(), "image/png", 100, null, null, DateTime.UtcNow)
        );

        await RemoveTenantBrandAssetHandler.Handle(
            new RemoveTenantBrandAssetCommand(
                PlatformTenant.Id,
                BrandSurface.Crm,
                BrandAssetKey.Favicon,
                OperatorStamps.Operator
            ),
            _repo,
            new FakeBrandingCloudStorageClient(),
            new CountingUnitOfWork(),
            _bus,
            new NoopCorrelationContext(),
            TimeProvider.System,
            CancellationToken.None
        );

        var audit = OperatorStamps.SingleAudit(_bus.Published);
        Assert.Equal(TenantOperatorAudit.BrandAssetRemoved, audit.Action);
        Assert.Contains("Favicon", audit.AfterJson);
    }

    [Fact]
    public async Task Reset_records_operator_audit()
    {
        _repo.Seed(
            PlatformTenant.Id,
            BrandSurface.Portal,
            b => b.SetColor(BrandColorToken.Primary, "#AA0000", DateTime.UtcNow)
        );

        await ResetTenantBrandSurfaceHandler.Handle(
            new ResetTenantBrandSurfaceCommand(PlatformTenant.Id, BrandSurface.Portal, OperatorStamps.Operator),
            _repo,
            new FakeBrandingCloudStorageClient(),
            new CountingUnitOfWork(),
            _bus,
            new NoopCorrelationContext(),
            TimeProvider.System,
            CancellationToken.None
        );

        var audit = OperatorStamps.SingleAudit(_bus.Published);
        Assert.Equal(TenantOperatorAudit.BrandSurfaceReset, audit.Action);
        Assert.Contains("Portal", audit.AfterJson);
    }

    // V2-F5-L04: la consola también resetea los colores de una oficina.
    [Fact]
    public async Task Colors_reset_records_operator_audit_after_save()
    {
        var tenantId = Guid.NewGuid();
        _repo.Seed(tenantId, BrandSurface.Crm, b => b.SetColor(BrandColorToken.Primary, "#AA0000", DateTime.UtcNow));
        var unitOfWork = new PublishOrderUnitOfWork(_bus);

        var result = await ResetTenantBrandColorsHandler.Handle(
            new ResetTenantBrandColorsCommand(tenantId, BrandSurface.Crm, OperatorStamps.Operator),
            _repo,
            unitOfWork,
            _bus,
            TimeProvider.System,
            CancellationToken.None
        );

        Assert.True(result.IsSuccess);
        var audit = OperatorStamps.SingleAudit(_bus.Published);
        Assert.Equal(TenantOperatorAudit.BrandColorsReset, audit.Action);
        Assert.Equal(tenantId, audit.TargetTenantId);
        Assert.Equal([0], unitOfWork.PublishedAtSave);
    }

    [Fact]
    public async Task Upload_records_operator_audit_once_saved()
    {
        var storage = new CatalogingStorage();
        _bus.InvokeHandler = async message =>
            await SaveTenantBrandAssetHandler.Handle(
                (SaveTenantBrandAssetCommand)message,
                _repo,
                storage,
                new CountingUnitOfWork(),
                _bus,
                TimeProvider.System,
                CancellationToken.None
            );

        var result = await UploadTenantBrandAssetHandler.Handle(
            new UploadTenantBrandAssetCommand(
                PlatformTenant.Id,
                BrandSurface.Crm,
                BrandAssetKey.Logo,
                OperatorStamps.OperatorId,
                [1, 2, 3],
                "image/png",
                "logo.png",
                OperatorStamps.Operator
            ),
            storage,
            _bus,
            CancellationToken.None
        );

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : null);
        var audit = OperatorStamps.SingleAudit(_bus.Published);
        Assert.Equal(TenantOperatorAudit.BrandAssetUploaded, audit.Action);
        Assert.Contains(storage.FileId.ToString(), audit.AfterJson);
        Assert.DoesNotContain("logo.png", audit.AfterJson);
    }

    private Task<Result> ColorsAsync(PlatformOperatorStamp? stamp) =>
        UpdateTenantBrandColorsHandler.Handle(
            new UpdateTenantBrandColorsCommand(PlatformTenant.Id, BrandSurface.Crm, "#1E466B", "#67BAF4", stamp),
            _repo,
            new CountingUnitOfWork(),
            _bus,
            TimeProvider.System,
            CancellationToken.None
        );

    private sealed class CatalogingStorage : ITenantBrandingCloudStorageClient
    {
        public Guid FileId { get; } = Guid.NewGuid();

        public Task<Result<TenantBrandStoredFile>> StoreAsync(
            Guid tenantId,
            TenantLogoUpload upload,
            CancellationToken ct = default
        ) => Task.FromResult(Result.Success(new TenantBrandStoredFile(FileId, "objects/logo")));

        public Task RequestCatalogAsync(
            Guid tenantId,
            TenantLogoUpload upload,
            TenantBrandStoredFile stored,
            Wolverine.IMessageBus bus,
            CancellationToken ct = default
        ) => Task.CompletedTask;

        public Task<Result<TenantLogoDownloadUrl>> GetDownloadUrlAsync(
            Guid tenantId,
            Guid fileId,
            CancellationToken ct = default
        ) => throw new NotSupportedException();

        public Task<Result> DeleteAsync(Guid tenantId, Guid fileId, CancellationToken ct = default) =>
            Task.FromResult(Result.Success());
    }
}
