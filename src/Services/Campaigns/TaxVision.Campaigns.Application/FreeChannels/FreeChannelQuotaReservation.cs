using TaxVision.Campaigns.Domain.Campaigns;

namespace TaxVision.Campaigns.Application.FreeChannels;

/// <summary>
/// Lo que dejó la reserva al abrir un run: los canales de un agendado que no tenían cuota (sus unidades quedan
/// <c>Skipped(quota_exceeded)</c>) y los avisos a publicar después de guardar.
/// </summary>
public sealed record FreeChannelQuotaReservation(
    IReadOnlyList<CampaignChannel> Exceeded,
    FreeChannelQuotaMessages Messages
);
