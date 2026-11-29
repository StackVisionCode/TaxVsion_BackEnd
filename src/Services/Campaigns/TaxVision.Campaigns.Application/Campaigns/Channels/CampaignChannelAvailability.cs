using BuildingBlocks.Results;
using Microsoft.Extensions.Options;
using TaxVision.Campaigns.Domain.Campaigns;
using TaxVision.Campaigns.Domain.Runs;

namespace TaxVision.Campaigns.Application.Campaigns.Channels;

/// <summary>
/// Aplica los interruptores de canal: con Push o In-App apagado no se crea, edita ni envía una campaña con ese canal,
/// y los envíos agendados de antes salen sin sus unidades. Todo run pasa por <see cref="ApplyTo"/> al abrirse.
/// </summary>
public sealed class CampaignChannelAvailability(IOptions<CampaignChannelsOptions> options)
{
    public bool IsAvailable(CampaignChannel channel) =>
        channel switch
        {
            CampaignChannel.Push => options.Value.Push.Enabled,
            CampaignChannel.InApp => options.Value.InApp.Enabled,
            _ => true,
        };

    /// <summary>Falla con <c>Campaign.Channel.Disabled</c> si algún canal elegido está apagado.</summary>
    public Result EnsureAvailable(CampaignChannel channels)
    {
        foreach (var channel in Switched)
            if (channels.HasFlag(channel) && !IsAvailable(channel))
                return Result.Failure(CampaignErrors.ChannelDisabled(channel));
        return Result.Success();
    }

    /// <summary>Los canales elegidos que hoy se pueden usar.</summary>
    public CampaignChannel Usable(CampaignChannel channels)
    {
        foreach (var channel in Switched)
            if (!IsAvailable(channel))
                channels &= ~channel;
        return channels;
    }

    /// <summary>
    /// Regla única al abrir un run: manual con unidades de un canal apagado → <c>Campaign.Channel.Disabled</c>;
    /// agendado → esas unidades no salen y el resto sigue.
    /// </summary>
    public Result<IReadOnlyCollection<RunRecipientDraft>> ApplyTo(
        IReadOnlyCollection<RunRecipientDraft> units,
        bool manual
    )
    {
        if (manual)
            foreach (var unit in units)
                if (!IsAvailable(unit.Channel))
                    return Result.Failure<IReadOnlyCollection<RunRecipientDraft>>(
                        CampaignErrors.ChannelDisabled(unit.Channel)
                    );
        return Result.Success(WithoutSwitchedOff(units));
    }

    /// <summary>Las unidades de los canales encendidos (lo que de verdad sale).</summary>
    public IReadOnlyCollection<RunRecipientDraft> WithoutSwitchedOff(IReadOnlyCollection<RunRecipientDraft> units) =>
        units.Where(unit => IsAvailable(unit.Channel)).ToList();

    public CampaignChannelAvailabilityResponse Describe() =>
        new(true, true, IsAvailable(CampaignChannel.Push), IsAvailable(CampaignChannel.InApp));

    // Canales con interruptor de plataforma.
    private static readonly CampaignChannel[] Switched = [CampaignChannel.Push, CampaignChannel.InApp];
}
