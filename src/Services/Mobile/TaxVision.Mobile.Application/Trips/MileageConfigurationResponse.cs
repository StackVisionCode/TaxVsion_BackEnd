namespace TaxVision.Mobile.Application.Trips;

/// <summary>Tasa del IRS para un propósito y una fecha. <c>RateId</c> a <c>IsConfigured</c> conservan su nombre.</summary>
public sealed record MileageConfigurationResponse(
    DateOnly Date,
    string Purpose,
    string DistanceUnit,
    Guid? RateId,
    decimal? MileageRate,
    string? Currency,
    bool IsConfigured,
    bool IsDeductible,
    string? Source,
    string? SourceUrl,
    DateOnly? EffectiveFrom,
    DateOnly? EffectiveTo
);
