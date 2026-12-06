using BuildingBlocks.Messaging.ClientFormsIntegrationEvents;
using Wolverine.Attributes;

namespace BuildingBlocks.Messaging.CalendarIntegrationEvents;

/// <summary>
/// Su anfitrión dejó de atender y nadie más estaba libre a esa hora (DV2-07): el visitante recibe un enlace de
/// gestión nuevo para elegir otra hora antes de <see cref="RescheduleByUtc"/>. Como los demás avisos al visitante,
/// lleva solo lo necesario para escribirle; Notification lo envía como confidencial.
/// </summary>
[MessageIdentity("calendar.public_booking_needs_reschedule.v1")]
public sealed record PublicBookingNeedsRescheduleIntegrationEvent : IntegrationEvent
{
    public required Guid BookingId { get; init; }
    public required string PageTitle { get; init; }
    public required DateTime StartUtc { get; init; }
    public required int DurationMinutes { get; init; }
    public required string Language { get; init; }
    public required PublicBookingVisitor Visitor { get; init; }
    public required DateTime RescheduleByUtc { get; init; }
    public required int ManagementTokenVersion { get; init; }
    public required ProtectedPayload ProtectedManagementToken { get; init; }
}
