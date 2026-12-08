namespace TaxVision.Mobile.Domain.Trips;

/// <summary>Solo <see cref="Published"/> se aplica; las otras versiones quedan como historial.</summary>
public enum StandardMileageRateStatus
{
    Published,
    Superseded,
    Withdrawn,
}
