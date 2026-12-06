using System.Linq;
using BuildingBlocks.Common;
using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using TaxVision.Tenant.Application.Brands.Abstractions;
using TaxVision.Tenant.Application.Platform;
using TaxVision.Tenant.Application.Tenants.Abstractions;
using TaxVision.Tenant.Domain.Enums;
using Wolverine;

namespace TaxVision.Tenant.Application.Brands.Commands;

/// <summary>Elimina un asset (logo o favicon): borra el archivo de CloudStorage y lo quita de la
/// marca. Idempotente: sin ese asset, es un no-op exitoso. Si era un logo (CRM o Portal), publica
/// TenantLogoRemoved con su superficie para que correos, PDF y certificados dejen de mostrarlo.</summary>
public sealed record RemoveTenantBrandAssetCommand(
    Guid TenantId,
    BrandSurface Surface,
    BrandAssetKey Key,
    PlatformOperatorStamp? Operator = null
);

public static class RemoveTenantBrandAssetHandler
{
    public static async Task<Result> Handle(
        RemoveTenantBrandAssetCommand cmd,
        ITenantBrandRepository repo,
        ITenantBrandingCloudStorageClient client,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        ICorrelationContext correlation,
        TimeProvider clock,
        CancellationToken ct
    )
    {
        var brand = await repo.GetAsync(cmd.TenantId, cmd.Surface, ct);
        var asset = brand?.Assets.FirstOrDefault(a => a.Key == cmd.Key);
        if (brand is null || asset is null)
            return Result.Success();

        var audit = TenantOperatorAudit.Build(
            cmd.Operator,
            new PlatformOperatorAction(TenantOperatorAudit.BrandAssetRemoved, "TenantBrand", cmd.Surface.ToString())
            {
                TargetTenantId = cmd.TenantId,
                After = new
                {
                    surface = cmd.Surface.ToString(),
                    asset = cmd.Key.ToString(),
                    fileId = asset.FileId,
                },
            }
        );
        if (audit.IsFailure)
            return audit;

        var deleteResult = await client.DeleteAsync(cmd.TenantId, asset.FileId, ct);
        if (deleteResult.IsFailure)
            return deleteResult;

        var nowUtc = clock.GetUtcNow().UtcDateTime;
        brand.RemoveAsset(cmd.Key, nowUtc);

        await unitOfWork.SaveChangesAsync(ct);
        await BrandCommandSupport.RequestInvalidationAsync(bus, cmd.TenantId, cmd.Surface);
        await BrandLogoEvents.PublishRemovedIfLogoAsync(bus, correlation, cmd.TenantId, cmd.Surface, cmd.Key, nowUtc);
        await TenantOperatorAudit.PublishAsync(bus, audit.Value);
        return Result.Success();
    }
}
