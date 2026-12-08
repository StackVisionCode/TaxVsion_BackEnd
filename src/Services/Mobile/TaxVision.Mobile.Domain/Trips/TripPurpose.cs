namespace TaxVision.Mobile.Domain.Trips;

public static class TripPurpose
{
    public const string Personal = "personal";

    public static bool IsValid(string? purpose) => purpose is Personal || IsDeductible(purpose);

    /// <summary>Propósitos con tasa estándar del IRS. Personal no es deducible.</summary>
    public static bool IsDeductible(string? purpose) => purpose is "business" or "medical" or "moving" or "charity";
}
