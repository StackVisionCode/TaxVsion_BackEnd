using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using TaxVision.Tenant.Application.Brands.Abstractions;
using TaxVision.Tenant.Application.Platform;
using TaxVision.Tenant.Domain.Enums;
using Wolverine;

namespace TaxVision.Tenant.Application.Brands.Commands;

/// <summary>Quita todos los colores de una superficie: vuelve a los defaults del sistema. Idempotente.</summary>
public sealed record ResetTenantBrandColorsCommand(
    Guid TenantId,
    BrandSurface Surface,
    PlatformOperatorStamp? Operator = null
);

public static class ResetTenantBrandColorsHandler
{
    public static async Task<Result> Handle(
        ResetTenantBrandColorsCommand cmd,
        ITenantBrandRepository repo,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        TimeProvider clock,
        CancellationToken ct
    )
    {
        var brand = await repo.GetAsync(cmd.TenantId, cmd.Surface, ct);
        if (brand is null)
            return Result.Success(); // nada que resetear = ya está en default

        var audit = TenantOperatorAudit.Build(
            cmd.Operator,
            new PlatformOperatorAction(TenantOperatorAudit.BrandColorsReset, "TenantBrand", cmd.Surface.ToString())
            {
                TargetTenantId = cmd.TenantId,
                After = new { surface = cmd.Surface.ToString() },
            }
        );
        if (audit.IsFailure)
            return audit;

        brand.ResetColors(clock.GetUtcNow().UtcDateTime);

        await unitOfWork.SaveChangesAsync(ct);
        await BrandCommandSupport.RequestInvalidationAsync(bus, cmd.TenantId, cmd.Surface);
        await TenantOperatorAudit.PublishAsync(bus, audit.Value);
        return Result.Success();
    }
}
