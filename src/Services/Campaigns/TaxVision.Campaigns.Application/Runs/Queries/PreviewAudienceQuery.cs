using BuildingBlocks.Results;
using TaxVision.Campaigns.Application.Campaigns.Abstractions;
using TaxVision.Campaigns.Application.Campaigns.Channels;
using TaxVision.Campaigns.Application.Runs.Abstractions;
using TaxVision.Campaigns.Application.Runs.Audience;
using TaxVision.Campaigns.Domain.Campaigns;
using TaxVision.Campaigns.Domain.Runs;

namespace TaxVision.Campaigns.Application.Runs.Queries;

/// <summary>
/// Resuelve la audiencia (listas + manual + clientes) SIN iniciar un run, para el <b>preview de costo</b>
/// antes de enviar (00_Plan §10.2). Devuelve el conteo de unidades por canal ya depurado (opt-out/dedupe),
/// con el que el front cotiza en el Wallet. SIN efectos ni dinero.
/// </summary>
public sealed record PreviewAudienceQuery(
    Guid TenantId,
    Guid CampaignId,
    IReadOnlyList<Guid> ContactListIds,
    IReadOnlyList<ManualAudienceEntry> Manual,
    bool IncludeCustomers = false,
    bool CanViewAllCustomers = true,
    Guid TriggeredByUserId = default,
    IReadOnlyList<Guid>? CustomerIds = null
);

/// <summary>
/// Conteo de la audiencia resuelta. <see cref="RecipientCount"/> = destinatarios distintos; los contadores
/// por canal son unidades (destinatario×canal). Solo Email/SMS se cobran (<see cref="BillableChannels"/>);
/// Push e In-App son del sistema (gratis) y WhatsApp está oculto. <see cref="ByChannel"/> (PD1) = elegibles y
/// excluidos por canal y motivo.
/// </summary>
public sealed record AudiencePreviewResponse(
    int RecipientCount,
    long Email,
    long Sms,
    long Push,
    long WhatsApp,
    long InApp = 0,
    IReadOnlyList<AudienceChannelEligibility>? ByChannel = null
);

public static class PreviewAudienceHandler
{
    public static async Task<Result<AudiencePreviewResponse>> Handle(
        PreviewAudienceQuery query,
        ICampaignRepository campaigns,
        CampaignAudienceService audience,
        CampaignChannelAvailability channels,
        AudienceEligibilityPreview eligibility,
        IAudiencePreviewCache cache,
        CancellationToken ct
    )
    {
        var campaign = await campaigns.GetByIdAsync(query.TenantId, query.CampaignId, ct);
        if (campaign is null)
            return Result.Failure<AudiencePreviewResponse>(CampaignErrors.NotFound);

        // PD1: 60 s por campaña y audiencia (la vista previa pregunta a Notification).
        return await cache.GetOrComputeAsync(
            AudiencePreviewKey.For(query, campaign),
            () => ComputeAsync(query, campaign, audience, channels, eligibility, ct)
        );
    }

    private static async Task<Result<AudiencePreviewResponse>> ComputeAsync(
        PreviewAudienceQuery query,
        Campaign campaign,
        CampaignAudienceService audience,
        CampaignChannelAvailability channels,
        AudienceEligibilityPreview eligibility,
        CancellationToken ct
    )
    {
        var resolved = await audience.ResolveAsync(
            campaign,
            new CampaignAudienceRequest(
                query.TriggeredByUserId,
                query.ContactListIds ?? [],
                query.Manual ?? [],
                query.IncludeCustomers,
                query.CustomerIds,
                query.CanViewAllCustomers
            ),
            ct
        );
        if (resolved.IsFailure)
            return Result.Failure<AudiencePreviewResponse>(resolved.Error);

        var byChannel = await eligibility.DescribeAsync(campaign, resolved.Value, ct);
        return Result.Success(Count(channels, resolved.Value) with { ByChannel = byChannel });
    }

    // Solo lo que sale: ni canales apagados ni exclusiones (Skipped) se cotizan o cuentan como destinatarios.
    private static AudiencePreviewResponse Count(
        CampaignChannelAvailability channels,
        IReadOnlyList<RunRecipientDraft> resolved
    )
    {
        var units = channels.WithoutSwitchedOff(resolved).Where(u => u.SkipReason is null).ToList();

        long email = 0,
            sms = 0,
            push = 0,
            whatsApp = 0,
            inApp = 0;
        foreach (var unit in units)
            switch (unit.Channel)
            {
                case CampaignChannel.Email:
                    email++;
                    break;
                case CampaignChannel.Sms:
                    sms++;
                    break;
                case CampaignChannel.Push:
                    push++;
                    break;
                case CampaignChannel.WhatsApp:
                    whatsApp++;
                    break;
                case CampaignChannel.InApp:
                    inApp++;
                    break;
            }

        var recipientCount = units.Select(u => u.ContactRef).Distinct().Count();
        return new AudiencePreviewResponse(recipientCount, email, sms, push, whatsApp, inApp);
    }
}
