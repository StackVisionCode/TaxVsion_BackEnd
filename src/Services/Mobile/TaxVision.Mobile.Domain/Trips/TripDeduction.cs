namespace TaxVision.Mobile.Domain.Trips;

/// <summary>Por qué un viaje tiene, o no, deducción estimada.</summary>
public enum TripDeductionStatus
{
    Calculated,

    /// <summary>El viaje no ha terminado.</summary>
    Pending,

    /// <summary>Viaje personal.</summary>
    NotDeductible,

    /// <summary>El catálogo no tiene tasa del IRS para esa fecha.</summary>
    RateMissing,
    Cancelled,
}

/// <summary>Lo que hace falta de un viaje para saber su deducción; los tres últimos son lo fijado al cerrarlo.</summary>
public sealed record TripDeductionFacts(
    string Purpose,
    TripStatus Status,
    DateTime StartedAtUtc,
    double DistanceMeters,
    Guid? RateId,
    decimal? RatePerMile,
    decimal? Amount
);

/// <summary><c>CalculatedLater</c>: el viaje no tenía la tasa fijada y se calculó al leerlo.</summary>
public sealed record TripDeduction(
    TripDeductionStatus Status,
    StandardMileageRate? Rate = null,
    decimal? RatePerMile = null,
    decimal? Amount = null,
    bool CalculatedLater = false
);
