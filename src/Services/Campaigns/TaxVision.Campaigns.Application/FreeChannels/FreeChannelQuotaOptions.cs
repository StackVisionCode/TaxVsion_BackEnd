namespace TaxVision.Campaigns.Application.FreeChannels;

/// <summary>Opciones de la cuota de Push e In-App (<c>Campaigns:FreeChannels:Quota</c>).</summary>
public sealed class FreeChannelQuotaOptions
{
    public const string SectionName = "Campaigns:FreeChannels:Quota";

    /// <summary>
    /// Vida de una reserva sin cierre: pasada, el barrido de runs la libera. Por encima del cierre por tiempo de los runs
    /// en envío (48 h, <c>Campaigns:RunSweep:StaleAfterHours</c>) para no soltar la de un run que todavía cierra.
    /// </summary>
    public double ReservationLifetimeHours { get; set; } = 72;
}
