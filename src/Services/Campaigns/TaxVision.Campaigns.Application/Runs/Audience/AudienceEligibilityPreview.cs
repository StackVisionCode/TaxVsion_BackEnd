using TaxVision.Campaigns.Application.Campaigns.Channels;
using TaxVision.Campaigns.Application.FreeChannels;
using TaxVision.Campaigns.Application.FreeChannels.Abstractions;
using TaxVision.Campaigns.Application.Runs.Abstractions;
using TaxVision.Campaigns.Application.Runs.Queries;
using TaxVision.Campaigns.Domain.Campaigns;
using TaxVision.Campaigns.Domain.FreeChannels;
using TaxVision.Campaigns.Domain.Runs;

namespace TaxVision.Campaigns.Application.Runs.Audience;

/// <summary>
/// PD1: por canal elegido, cuántos se seleccionaron, cuántos recibirían y por qué se excluye al resto. Primero las
/// exclusiones de Campaigns (sin cliente, archivado, baja, canal apagado o restringido, tope por destinatario) y
/// después, para Push e In-App, las de Notification (cuenta, usuario, preferencia, dispositivo, acceso). PB2: en
/// Push e In-App, lo que queda de la cuota del mes y si los elegibles no caben.
/// </summary>
public sealed class AudienceEligibilityPreview(
    CampaignChannelAvailability availability,
    FreeChannelGuard freeChannels,
    ICampaignReachabilityClient reachability,
    IFreeChannelLimitsReader policy,
    FreeChannelQuota quota
)
{
    public const string ChannelDisabledReason = "channel_disabled";

    // WhatsApp está oculto: no tiene fila en el panel.
    private static readonly CampaignChannel[] Reported =
    [
        CampaignChannel.Email,
        CampaignChannel.Sms,
        CampaignChannel.Push,
        CampaignChannel.InApp,
    ];

    public async Task<IReadOnlyList<AudienceChannelEligibility>> DescribeAsync(
        Campaign campaign,
        IReadOnlyCollection<RunRecipientDraft> units,
        CancellationToken ct
    )
    {
        var usable = await availability.UsableAsync(FreeCampaignChannels.All, ct);
        var screened = await freeChannels.PreviewAsync(campaign.TenantId, WithSwitchedOffSkipped(units, usable), ct);
        var lookup = await LookupAsync(campaign, screened, ct);
        var rows = new List<AudienceChannelEligibility>();
        foreach (var channel in Reported.Where(channel => campaign.Channels.HasFlag(channel)))
            rows.Add(await WithQuotaAsync(campaign.TenantId, Summarize(channel, screened, lookup), channel, ct));
        return rows;
    }

    private async Task<AudienceChannelEligibility> WithQuotaAsync(
        Guid tenantId,
        AudienceChannelEligibility row,
        CampaignChannel channel,
        CancellationToken ct
    )
    {
        if (!FreeCampaignChannels.IsFree(channel))
            return row;
        var preview = await quota.PreviewAsync(tenantId, channel, row.Eligible, ct);
        return row with
        {
            QuotaExceeded = preview.Exceeded,
            QuotaRemaining = preview.Remaining,
            QuotaLimit = preview.Limit,
        };
    }

    // Las unidades de un canal apagado se marcan; las de canales sin interruptor siguen.
    private static IReadOnlyCollection<RunRecipientDraft> WithSwitchedOffSkipped(
        IReadOnlyCollection<RunRecipientDraft> units,
        CampaignChannel usable
    ) =>
        units
            .Select(unit =>
                unit.SkipReason is null && FreeCampaignChannels.IsFree(unit.Channel) && !usable.HasFlag(unit.Channel)
                    ? unit with
                    {
                        SkipReason = ChannelDisabledReason,
                    }
                    : unit
            )
            .ToList();

    // Solo se pregunta por los clientes que aún saldrían por Push o In-App. Null = no hizo falta preguntar.
    private async Task<CampaignReachabilityLookup?> LookupAsync(
        Campaign campaign,
        IReadOnlyCollection<RunRecipientDraft> units,
        CancellationToken ct
    )
    {
        var customerIds = units
            .Where(unit => unit.SkipReason is null && FreeCampaignChannels.IsFree(unit.Channel))
            .Select(unit => CustomerIdOf(unit))
            .OfType<Guid>()
            .Distinct()
            .ToList();
        if (customerIds.Count == 0)
            return null;
        var limits = await policy.GetAsync(ct);
        return await reachability.GetAsync(
            campaign.TenantId,
            customerIds,
            campaign.Purpose,
            limits.DeviceFreshness.Days,
            ct
        );
    }

    private static AudienceChannelEligibility Summarize(
        CampaignChannel channel,
        IReadOnlyCollection<RunRecipientDraft> units,
        CampaignReachabilityLookup? lookup
    )
    {
        var ofChannel = units.Where(unit => unit.Channel == channel).ToList();
        var reasons = ofChannel
            .Select(unit => unit.SkipReason ?? ReachabilityReason(unit, lookup))
            .OfType<string>()
            .GroupBy(reason => reason, StringComparer.Ordinal)
            .Select(group => new AudienceExclusionCount(group.Key, group.Count()))
            .OrderByDescending(reason => reason.Count)
            .ThenBy(reason => reason.Reason, StringComparer.Ordinal)
            .ToList();
        var excluded = reasons.Sum(reason => reason.Count);
        var isChecked = !FreeCampaignChannels.IsFree(channel) || lookup is null || lookup.IsComplete;
        return new AudienceChannelEligibility(
            channel.ToString(),
            ofChannel.Count,
            ofChannel.Count - excluded,
            excluded,
            reasons,
            isChecked
        );
    }

    private static string? ReachabilityReason(RunRecipientDraft unit, CampaignReachabilityLookup? lookup) =>
        lookup is not null && FreeCampaignChannels.IsFree(unit.Channel) && CustomerIdOf(unit) is { } customerId
            ? lookup.ReasonFor(customerId, unit.Channel)
            : null;

    // En Push e In-App la unidad es el cliente.
    private static Guid? CustomerIdOf(RunRecipientDraft unit) =>
        Guid.TryParse(unit.ContactRef, out var id) && id != Guid.Empty ? id : null;
}
