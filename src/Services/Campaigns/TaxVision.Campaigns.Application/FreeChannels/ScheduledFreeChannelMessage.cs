namespace TaxVision.Campaigns.Application.FreeChannels;

/// <summary>Mensaje que sale más tarde (puesta al día del resumen de uso regulado).</summary>
public sealed record ScheduledFreeChannelMessage(object Message, DateTimeOffset At);
