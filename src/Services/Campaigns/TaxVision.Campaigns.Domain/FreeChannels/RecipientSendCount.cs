namespace TaxVision.Campaigns.Domain.FreeChannels;

/// <summary>Envíos de campaña que ya recibió un cliente por un canal: hoy y en los últimos 7 días de la oficina.</summary>
public sealed record RecipientSendCount(int Today, int LastSevenDays)
{
    public static RecipientSendCount None { get; } = new(0, 0);
}
