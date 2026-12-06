using BuildingBlocks.Domain;

namespace TaxVision.Calendar.Domain.PublicBookings.Events;

/// <summary>Cambió un anfitrión de la página (alta, edición, baja, pausa o regreso). Sin datos de contacto.</summary>
public sealed record BookingPageHostChangedDomainEvent(
    Guid BookingPageId,
    Guid TenantId,
    Guid UserId,
    BookingPageHostChange Change,
    DateTime OccurredAtUtc
) : IDomainEvent;
