using BuildingBlocks.Common;
using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using TaxVision.Tenant.Application.Platform.Abstractions;
using Wolverine;

namespace TaxVision.Tenant.Application.Platform.Commands;

public sealed record UpdatePlatformSettingsCommand(
    Guid ActorId,
    string BrandName,
    string LegalName,
    string BaseDomain,
    string ApiHost,
    string SupportEmail,
    string BillingEmail,
    PlatformOperatorStamp? Operator = null
)
{
    /// <summary>Correo general, teléfono y dirección; null = conservar los vigentes.</summary>
    public Domain.Platform.PlatformContact? Contact { get; init; }

    /// <summary>D-77: agente DMCA; null = conservar el vigente.</summary>
    public Domain.Platform.PlatformDmcaAgent? DmcaAgent { get; init; }

    /// <summary>PW-27: EIN de la plataforma; null = conservar, vacío = borrar.</summary>
    public string? TaxId { get; init; }

    /// <summary>V2-F8-L13: el PUT de marca lo apaga; el dominio va por <c>PUT platform/settings/domain</c>.</summary>
    public bool DomainChangeAllowed { get; init; } = true;
}

/// <summary>
/// El PlatformAdmin cambia la marca o el dominio de la plataforma. Si algo cambió, sube la versión y
/// publica la foto completa para que cada servicio la aplique. Un PUT idéntico no publica nada.
/// </summary>
public static class UpdatePlatformSettingsHandler
{
    public static async Task<Result<PlatformSettingsResponse>> Handle(
        UpdatePlatformSettingsCommand cmd,
        IPlatformSettingsRepository repository,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        ICorrelationContext correlation,
        TimeProvider clock,
        CancellationToken ct
    )
    {
        var settings = await repository.GetAsync(ct);
        if (settings is null)
            return Result.Failure<PlatformSettingsResponse>(PlatformSettingsMapping.NotFound);

        if (!cmd.DomainChangeAllowed && settings.ChangesDomain(cmd.BaseDomain, cmd.ApiHost))
            return Result.Failure<PlatformSettingsResponse>(
                PlatformSettingsMapping.DomainChangeRequiresDedicatedEndpoint
            );

        var before = Snapshot(settings);
        var changed = settings.Update(
            cmd.BrandName,
            cmd.LegalName,
            cmd.BaseDomain,
            cmd.ApiHost,
            cmd.SupportEmail,
            cmd.BillingEmail,
            cmd.ActorId,
            clock.GetUtcNow().UtcDateTime,
            cmd.Contact,
            cmd.DmcaAgent,
            cmd.TaxId
        );
        if (changed.IsFailure)
            return Result.Failure<PlatformSettingsResponse>(changed.Error);

        if (changed.Value)
        {
            var audit = TenantOperatorAudit.Build(
                cmd.Operator,
                new PlatformOperatorAction(TenantOperatorAudit.SettingsUpdated, "PlatformSettings", "platform")
                {
                    Before = before,
                    After = Snapshot(settings),
                }
            );
            if (audit.IsFailure)
                return Result.Failure<PlatformSettingsResponse>(audit.Error);

            await unitOfWork.SaveChangesAsync(ct);
            await bus.PublishAsync(settings.ToChangedEvent(correlation.CorrelationId));
            await TenantOperatorAudit.PublishAsync(bus, audit.Value);
        }

        return Result.Success(settings.ToResponse());
    }

    // Solo datos de la plataforma (marca, dominio, correos, teléfono, dirección y agente DMCA).
    internal static object Snapshot(Domain.Platform.PlatformSettings s) =>
        new
        {
            brandName = s.BrandName,
            legalName = s.LegalName,
            baseDomain = s.BaseDomain,
            apiHost = s.ApiHost,
            supportEmail = s.SupportEmail,
            billingEmail = s.BillingEmail,
            contactEmail = s.ContactEmail,
            phone = s.Phone,
            address = s.Contact.Address,
            taxId = s.TaxId,
            dmcaAgent = new
            {
                name = s.DmcaAgentName,
                address = s.DmcaAgentAddress,
                email = s.DmcaAgentEmail,
                phone = s.DmcaAgentPhone,
            },
        };
}
