using BuildingBlocks.Common;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using TaxVision.Tenant.Application.Brands.Abstractions;
using Wolverine;

namespace TaxVision.Tenant.Application.Brands.Commands;

public sealed record ResetOfficeEmailBrandingCommand(Guid TenantId, Guid ActorId);

/// <summary>«Reset to defaults»: vuelve al diseño de la plataforma. Sin marca guardada no hace nada.</summary>
public static class ResetOfficeEmailBrandingHandler
{
    public static async Task<Result<OfficeEmailBrandingResponse>> Handle(
        ResetOfficeEmailBrandingCommand command,
        IOfficeEmailBrandingRepository brandings,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        ICorrelationContext correlation,
        TimeProvider clock,
        CancellationToken ct
    )
    {
        var stored = await brandings.GetAsync(command.TenantId, ct);
        if (stored is null)
            return Result.Success(
                OfficeEmailBrandingResponse.From(Domain.Brands.OfficeEmailBranding.CreateDefault(command.TenantId))
            );

        stored.Reset(command.ActorId, clock.GetUtcNow().UtcDateTime);
        await UpdateOfficeEmailBrandingHandler.SaveAndPublishAsync(
            stored,
            isNew: false,
            brandings,
            unitOfWork,
            bus,
            correlation,
            ct
        );
        return Result.Success(OfficeEmailBrandingResponse.From(stored));
    }
}
