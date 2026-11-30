namespace TaxVision.Subscription.Application.Seats.Queries.GetSeatPrices;

/// <summary>Precio vigente de un tipo de asiento y su edición (versión 0 = todavía sin edición).</summary>
public sealed record SeatPriceResponse(
    string SeatType,
    string Name,
    decimal? MonthlyUsd,
    decimal? YearlyUsd,
    Guid? EditionId,
    int EditionVersion
);
