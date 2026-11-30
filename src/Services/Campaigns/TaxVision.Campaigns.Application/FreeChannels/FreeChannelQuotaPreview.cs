namespace TaxVision.Campaigns.Application.FreeChannels;

/// <summary>Vista previa: lo que queda del mes y si la audiencia del canal no cabe (solo con límites aplicados).</summary>
public sealed record FreeChannelQuotaPreview(long Remaining, long Limit, bool Exceeded);
