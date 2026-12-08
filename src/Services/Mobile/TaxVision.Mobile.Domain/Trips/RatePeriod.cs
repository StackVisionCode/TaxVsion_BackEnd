namespace TaxVision.Mobile.Domain.Trips;

/// <summary>Tarifa por milla vigente desde una fecha, para un propósito.</summary>
public sealed record RatePeriod(string Purpose, DateOnly EffectiveFrom, decimal RatePerMile, string Currency);
