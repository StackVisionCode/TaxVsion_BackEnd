namespace TaxVision.Calendar.Domain.PublicBookings;

/// <summary>Qué le pasó a un anfitrión de la página.</summary>
public enum BookingPageHostChange
{
    Added,
    Updated,
    Removed,
    Paused,
    Resumed,
    Deactivated,
}
