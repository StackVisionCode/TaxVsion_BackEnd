using BuildingBlocks.Messaging.CalendarIntegrationEvents;
using TaxVision.Calendar.Application.PublicBookings.Abstractions;
using TaxVision.Calendar.Domain.PublicBookings.Events;
using Wolverine;

namespace TaxVision.Calendar.Application.PublicBookings.DomainEvents;

/// <summary>
/// V2-F7-L01: el cambio de anfitrión sale al fanout por el outbox, solo con ids, el cambio y la versión de la página
/// ya guardada. Sin nombres, correos ni datos del prospecto.
/// </summary>
public static class BookingPageHostChangedDomainEventHandler
{
    public static async Task<BookingPageHostChangedIntegrationEvent> Handle(
        BookingPageHostChangedDomainEvent domainEvent,
        IBookingPageRepository pages,
        Envelope envelope,
        CancellationToken ct
    )
    {
        var page = await pages.GetByIdAsync(domainEvent.TenantId, domainEvent.BookingPageId, ct);
        return ToIntegration(domainEvent, page?.Version ?? 0, envelope.CorrelationId ?? string.Empty);
    }

    /// <summary>El mismo aviso para el handler y para el job de reanudar (que no despacha eventos de dominio).</summary>
    public static BookingPageHostChangedIntegrationEvent ToIntegration(
        BookingPageHostChangedDomainEvent domainEvent,
        long version,
        string correlationId
    ) =>
        new()
        {
            TenantId = domainEvent.TenantId,
            CorrelationId = correlationId,
            BookingPageId = domainEvent.BookingPageId,
            UserId = domainEvent.UserId,
            Change = domainEvent.Change.ToString(),
            Version = version,
        };
}
