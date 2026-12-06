using BuildingBlocks.Common;
using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using TaxVision.Tenant.Application.Brands.Abstractions;
using TaxVision.Tenant.Application.Platform;
using Wolverine;

namespace TaxVision.Tenant.Application.Brands.Commands;

public sealed record ResetOfficeEmailBrandingCommand(
    Guid TenantId,
    Guid ActorId,
    PlatformOperatorStamp? Operator = null
);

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

        var audit = TenantOperatorAudit.Build(
            command.Operator,
            new PlatformOperatorAction(
                TenantOperatorAudit.EmailBrandingReset,
                "OfficeEmailBranding",
                command.TenantId.ToString()
            )
            {
                TargetTenantId = command.TenantId,
            }
        );
        if (audit.IsFailure)
            return Result.Failure<OfficeEmailBrandingResponse>(audit.Error);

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
        await TenantOperatorAudit.PublishAsync(bus, audit.Value);
        return Result.Success(OfficeEmailBrandingResponse.From(stored));
    }
}
