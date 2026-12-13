using BuildingBlocks.Results;
using TaxVision.Campaigns.Application.Campaigns.Abstractions;
using TaxVision.Campaigns.Application.Consent;
using TaxVision.Campaigns.Application.Consent.Abstractions;
using TaxVision.Campaigns.Application.Runs.Audience;
using TaxVision.Campaigns.Application.Unsubscribes;
using TaxVision.Campaigns.Domain.Campaigns;
using TaxVision.Campaigns.Domain.Runs;
using Wolverine;
using Wolverine.Attributes;

namespace TaxVision.Campaigns.Application.Runs.Commands;

/// <summary>Una persona destinataria del envío (se expande a una unidad por canal de la campaña).</summary>
public sealed record StartRunRecipient(string ContactRef, string? Email, string? PhoneE164);

/// <summary>
/// Arranca una ejecución (<c>send-now</c>) de una campaña sobre una lista de destinatarios. Slice 2:
/// audiencia manual explícita (Customer/Contactos/segmentos y el Scheduler llegan después). Cada
/// persona × cada canal de la campaña = una unidad; se hace fan-out del contrato
/// <c>campaign.dispatch.requested.v1</c> por unidad. SIN dinero.
/// </summary>
public sealed record StartCampaignRunCommand(
    Guid TenantId,
    Guid CampaignId,
    Guid TriggeredByUserId,
    IReadOnlyList<StartRunRecipient> Recipients,
    // Bearer de la sesión para autorizar el cobro en el Wallet on-behalf-of (F4). Null en rutas sin sesión
    // humana (p.ej. tests internos); entonces el cliente usa un token M2M del tenant.
    string? CallerBearerToken = null
);

/// <summary>
/// Orquestador sin transacción (patrón BB-8): el run se confirma en <c>Created</c>, el Wallet reserva fuera de cualquier
/// transacción y el resultado se aplica en otra unidad. La respuesta sigue saliendo en la misma petición.
/// </summary>
public static class StartCampaignRunHandler
{
    [NonTransactional]
    public static async Task<Result<CampaignRunResponse>> Handle(
        StartCampaignRunCommand command,
        ICampaignRepository campaigns,
        IEmailUnsubscribeRepository unsubscribes,
        IMarketingConsentRepository consents,
        IOfficeFooterRefRepository offices,
        CampaignRunStarter starter,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var campaign = await campaigns.GetByIdAsync(command.TenantId, command.CampaignId, ct);
        if (campaign is null)
            return Result.Failure<CampaignRunResponse>(CampaignErrors.NotFound);
        // CA-01: mismas reglas que el envío por audiencia: sin borradores y sin las bajas de correo.
        var sendable = campaign.EnsureReadyToSend();
        if (sendable.IsFailure)
            return Result.Failure<CampaignRunResponse>(sendable.Error);

        var units = await UnsubscribedAudience.ExcludeAsync(
            campaign.TenantId,
            ExpandUnits(campaign.Channels, command.Recipients),
            unsubscribes,
            ct
        );
        // F1-04 (CA-04, CA-08): las mismas exclusiones legales que la audiencia.
        units = await MarketingConsentAudience.ExcludeAsync(campaign.TenantId, units, consents, offices, ct);
        return await starter.StartAsync(
            campaign,
            "Manual",
            command.TriggeredByUserId,
            units,
            command.CallerBearerToken,
            bus,
            ct
        );
    }

    private static IReadOnlyList<RunRecipientDraft> ExpandUnits(
        CampaignChannel channels,
        IReadOnlyList<StartRunRecipient> recipients
    )
    {
        var activeChannels = Enum.GetValues<CampaignChannel>()
            .Where(c => c != CampaignChannel.None && channels.HasFlag(c))
            .ToList();

        var units = new List<RunRecipientDraft>();
        foreach (var recipient in recipients)
        foreach (var channel in activeChannels)
            units.Add(new RunRecipientDraft(recipient.ContactRef, channel, recipient.Email, recipient.PhoneE164));

        return units;
    }
}
