using BuildingBlocks.Results;
using TaxVision.Campaigns.Application.FreeChannels.Abstractions;
using TaxVision.Campaigns.Domain.Campaigns;
using TaxVision.Campaigns.Domain.FreeChannels;
using TaxVision.Campaigns.Domain.Runs;

namespace TaxVision.Campaigns.Application.Campaigns.Channels;

/// <summary>
/// Aplica los interruptores de canal de la política de plataforma (<see cref="FreeChannelPolicy"/>, caché corta): con
/// Push o In-App apagado no se crea, edita ni envía una campaña con ese canal, y los envíos agendados de antes salen
/// sin sus unidades. Todo run pasa por <see cref="ApplyToAsync"/> al abrirse.
/// </summary>
public sealed class CampaignChannelAvailability(IFreeChannelLimitsReader policy)
{
    public async Task<bool> IsAvailableAsync(CampaignChannel channel, CancellationToken ct) =>
        (await policy.GetAsync(ct)).IsChannelEnabled(channel);

    /// <summary>Falla con <c>Campaign.Channel.Disabled</c> si algún canal elegido está apagado.</summary>
    public async Task<Result> EnsureAvailableAsync(CampaignChannel channels, CancellationToken ct)
    {
        var limits = await policy.GetAsync(ct);
        foreach (var channel in Switched)
            if (channels.HasFlag(channel) && !limits.IsChannelEnabled(channel))
                return Result.Failure(CampaignErrors.ChannelDisabled(channel));
        return Result.Success();
    }

    /// <summary>Los canales elegidos que hoy se pueden usar.</summary>
    public async Task<CampaignChannel> UsableAsync(CampaignChannel channels, CancellationToken ct)
    {
        var limits = await policy.GetAsync(ct);
        foreach (var channel in Switched)
            if (!limits.IsChannelEnabled(channel))
                channels &= ~channel;
        return channels;
    }

    /// <summary>
    /// Regla única al abrir un run: manual con unidades de un canal apagado → <c>Campaign.Channel.Disabled</c>;
    /// agendado → esas unidades no salen y el resto sigue.
    /// </summary>
    public async Task<Result<IReadOnlyCollection<RunRecipientDraft>>> ApplyToAsync(
        IReadOnlyCollection<RunRecipientDraft> units,
        bool manual,
        CancellationToken ct
    )
    {
        var limits = await policy.GetAsync(ct);
        if (manual)
            foreach (var unit in units)
                if (!limits.IsChannelEnabled(unit.Channel))
                    return Result.Failure<IReadOnlyCollection<RunRecipientDraft>>(
                        CampaignErrors.ChannelDisabled(unit.Channel)
                    );
        return Result.Success(Enabled(units, limits));
    }

    /// <summary>Las unidades de los canales encendidos (lo que de verdad sale).</summary>
    public async Task<IReadOnlyCollection<RunRecipientDraft>> WithoutSwitchedOffAsync(
        IReadOnlyCollection<RunRecipientDraft> units,
        CancellationToken ct
    ) => Enabled(units, await policy.GetAsync(ct));

    public async Task<CampaignChannelAvailabilityResponse> DescribeAsync(CancellationToken ct)
    {
        var limits = await policy.GetAsync(ct);
        return new(
            true,
            true,
            limits.IsChannelEnabled(CampaignChannel.Push),
            limits.IsChannelEnabled(CampaignChannel.InApp)
        );
    }

    private static IReadOnlyCollection<RunRecipientDraft> Enabled(
        IReadOnlyCollection<RunRecipientDraft> units,
        FreeChannelLimits limits
    ) => units.Where(unit => limits.IsChannelEnabled(unit.Channel)).ToList();

    // Canales con interruptor de plataforma.
    private static readonly CampaignChannel[] Switched = [CampaignChannel.Push, CampaignChannel.InApp];
}
