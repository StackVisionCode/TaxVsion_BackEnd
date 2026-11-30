namespace TaxVision.Mobile.Domain.Vehicles;

/// <summary>Por qué falló la última foto subida. Solo sirve para que la app explique un fallo que llegó después.</summary>
public enum VehiclePhotoFailure
{
    Infected,
    Blocked,
    Rejected,
    StorageFull,
    TimedOut,
}
