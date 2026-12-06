using BuildingBlocks.Messaging.CalendarIntegrationEvents;

namespace TaxVision.Notification.Application.Consumers.Calendar.PublicBookings;

/// <summary><c>calendar.public_booking_needs_reschedule.v1</c>: al visitante, el enlace para elegir otra hora antes del plazo.</summary>
public static class PublicBookingNeedsRescheduleConsumer
{
    public static async Task Handle(
        PublicBookingNeedsRescheduleIntegrationEvent evt,
        PublicBookingEmails emails,
        CancellationToken ct
    )
    {
        await emails.SendNeedsRescheduleAsync(evt, ct);
    }
}
