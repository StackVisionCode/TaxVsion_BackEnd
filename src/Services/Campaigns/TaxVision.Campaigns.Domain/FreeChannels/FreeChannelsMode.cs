namespace TaxVision.Campaigns.Domain.FreeChannels;

/// <summary><c>Measure</c> registra lo que los topes habrían excluido o rechazado sin cambiar el envío; <c>Enforce</c> lo aplica.</summary>
public enum FreeChannelsMode
{
    Measure = 0,
    Enforce = 1,
}
