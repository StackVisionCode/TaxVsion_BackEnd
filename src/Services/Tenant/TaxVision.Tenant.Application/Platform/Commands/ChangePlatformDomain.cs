using BuildingBlocks.Common;
using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Platform.OperatorAudit;
using BuildingBlocks.Results;
using TaxVision.Tenant.Application.Platform.Abstractions;
using Wolverine;

namespace TaxVision.Tenant.Application.Platform.Commands;

public sealed record ChangePlatformDomainCommand(
    Guid ActorId,
    string BaseDomain,
    string ApiHost,
    string? Reason,
    PlatformOperatorStamp? Operator = null
);

/// <summary>
/// V2-F8-L13: el PlatformAdmin cambia el dominio base o el host de la API (permiso propio, reautenticación y motivo).
/// La marca y los correos quedan como están. No mueve DNS ni certificados: eso tiene que estar listo antes.
/// </summary>
public static class ChangePlatformDomainHandler
{
    public static async Task<Result<PlatformSettingsResponse>> Handle(
        ChangePlatformDomainCommand cmd,
        IPlatformSettingsRepository repository,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        ICorrelationContext correlation,
        TimeProvider clock,
        CancellationToken ct
    )
    {
        var reason = PlatformReason.Create(cmd.Reason);
        if (reason.IsFailure)
            return Result.Failure<PlatformSettingsResponse>(reason.Error);

        var settings = await repository.GetAsync(ct);
        if (settings is null)
            return Result.Failure<PlatformSettingsResponse>(PlatformSettingsMapping.NotFound);

        var before = UpdatePlatformSettingsHandler.Snapshot(settings);
        var changed = settings.Update(
            settings.BrandName,
            settings.LegalName,
            cmd.BaseDomain,
            cmd.ApiHost,
            settings.SupportEmail,
            settings.BillingEmail,
            cmd.ActorId,
            clock.GetUtcNow().UtcDateTime
        );
        if (changed.IsFailure)
            return Result.Failure<PlatformSettingsResponse>(changed.Error);
        if (!changed.Value)
            return Result.Success(settings.ToResponse());

        var audit = TenantOperatorAudit.Build(
            cmd.Operator,
            new PlatformOperatorAction(TenantOperatorAudit.DomainChanged, "PlatformSettings", "platform")
            {
                Reason = reason.Value.Value,
                Before = before,
                After = UpdatePlatformSettingsHandler.Snapshot(settings),
            }
        );
        if (audit.IsFailure)
            return Result.Failure<PlatformSettingsResponse>(audit.Error);

        await unitOfWork.SaveChangesAsync(ct);
        await bus.PublishAsync(settings.ToChangedEvent(correlation.CorrelationId));
        await TenantOperatorAudit.PublishAsync(bus, audit.Value);
        return Result.Success(settings.ToResponse());
    }
}
