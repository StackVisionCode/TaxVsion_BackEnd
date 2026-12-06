using Wolverine.Attributes;

namespace BuildingBlocks.Messaging.CalendarIntegrationEvents;

/// <summary>
/// V2-F7-L01: cambió un anfitrión de una página de demos de la plataforma. Solo ids, el cambio
/// (<c>Added</c>, <c>Updated</c>, <c>Removed</c>, <c>Paused</c>, <c>Resumed</c>, <c>Deactivated</c>) y la versión de la
/// página leída después del cambio; sin nombres, correos ni datos del prospecto.
/// </summary>
[MessageIdentity("calendar.booking_page_host.changed.v1")]
public sealed record BookingPageHostChangedIntegrationEvent : IntegrationEvent
{
    public required Guid BookingPageId { get; init; }
    public required Guid UserId { get; init; }
    public required string Change { get; init; }
    public required long Version { get; init; }
}
