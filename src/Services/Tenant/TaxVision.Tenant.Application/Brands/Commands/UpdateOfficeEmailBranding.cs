using BuildingBlocks.Common;
using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using TaxVision.Tenant.Application.Brands.Abstractions;
using TaxVision.Tenant.Application.Platform;
using TaxVision.Tenant.Domain.Brands;
using Wolverine;

namespace TaxVision.Tenant.Application.Brands.Commands;

/// <param name="ExpectedVersion">La versión que leyó el CRM; otra = alguien guardó antes (409).</param>
public sealed record UpdateOfficeEmailBrandingCommand(
    Guid TenantId,
    Guid ActorId,
    OfficeEmailBrandingDraft Draft,
    long ExpectedVersion,
    PlatformOperatorStamp? Operator = null
);

/// <summary>
/// SCR-PB: guarda la marca de correo y recién después publica el estado completo (outbox). Sin cambios no guarda ni
/// publica: un PUT repetido es idempotente.
/// </summary>
public static class UpdateOfficeEmailBrandingHandler
{
    public static async Task<Result<OfficeEmailBrandingResponse>> Handle(
        UpdateOfficeEmailBrandingCommand command,
        IOfficeEmailBrandingRepository brandings,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        ICorrelationContext correlation,
        TimeProvider clock,
        CancellationToken ct
    )
    {
        var stored = await brandings.GetAsync(command.TenantId, ct);
        var branding = stored ?? OfficeEmailBranding.CreateDefault(command.TenantId);
        if (branding.Version != command.ExpectedVersion)
            return Result.Failure<OfficeEmailBrandingResponse>(OfficeEmailBrandingErrors.VersionConflict);

        var changed = branding.Update(command.Draft, command.ActorId, clock.GetUtcNow().UtcDateTime);
        if (changed.IsFailure)
            return Result.Failure<OfficeEmailBrandingResponse>(changed.Error);

        if (!changed.Value)
            return Result.Success(OfficeEmailBrandingResponse.From(branding));

        // Desde la consola queda en la auditoría (sin la firma ni el pie: son textos de la oficina).
        var audit = TenantOperatorAudit.Build(
            command.Operator,
            new PlatformOperatorAction(
                TenantOperatorAudit.EmailBrandingUpdated,
                "OfficeEmailBranding",
                command.TenantId.ToString()
            )
            {
                TargetTenantId = command.TenantId,
                After = new
                {
                    version = branding.Version,
                    headerStyle = command.Draft.HeaderStyle.ToString(),
                    primary = command.Draft.PrimaryColor,
                    accent = command.Draft.AccentColor,
                },
            }
        );
        if (audit.IsFailure)
            return Result.Failure<OfficeEmailBrandingResponse>(audit.Error);

        await SaveAndPublishAsync(branding, stored is null, brandings, unitOfWork, bus, correlation, ct);
        await TenantOperatorAudit.PublishAsync(bus, audit.Value);
        return Result.Success(OfficeEmailBrandingResponse.From(branding));
    }

    internal static async Task SaveAndPublishAsync(
        OfficeEmailBranding branding,
        bool isNew,
        IOfficeEmailBrandingRepository brandings,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        ICorrelationContext correlation,
        CancellationToken ct
    )
    {
        if (isNew)
            await brandings.AddAsync(branding, ct);
        await unitOfWork.SaveChangesAsync(ct);
        await bus.PublishAsync(OfficeEmailBrandingEvents.From(branding, correlation.CorrelationId));
    }
}
