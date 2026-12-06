using BuildingBlocks.Messaging.CalendarIntegrationEvents;
using TaxVision.Calendar.Application.PublicBookings.Abstractions;
using TaxVision.Calendar.Application.PublicBookings.DomainEvents;
using TaxVision.Calendar.Domain.PublicBookings;
using TaxVision.Calendar.Domain.PublicBookings.Events;

namespace TaxVision.Calendar.Application.PublicBookings;

/// <summary>Una página por tenant e id: así la referencia el job, que barre todos los tenants.</summary>
public sealed record BookingPageRef(Guid TenantId, Guid PageId);

/// <summary>Lo que hacen los jobs con una página de demos. Cada paso corre en su propia unidad (BB-3).</summary>
public static class BookingPageMaintenance
{
    /// <summary>V2-F7-L04: reanuda a los anfitriones pausados cuya fecha de regreso llegó. Null si no había ninguno.</summary>
    public static async Task<BookingPage?> ResumeDueHostsAsync(
        BookingPageRef target,
        IBookingPageRepository pages,
        DateTime nowUtc,
        CancellationToken ct
    )
    {
        var page = await pages.GetByIdAsync(target.TenantId, target.PageId, ct);
        return page is not null && page.ResumeDueHosts(nowUtc) > 0 ? page : null;
    }

    /// <summary>
    /// Los avisos de anfitrión de la página, después de guardar (con la versión nueva). El job no despacha eventos
    /// de dominio: salen explícitos y la página queda sin pendientes.
    /// </summary>
    public static IReadOnlyList<BookingPageHostChangedIntegrationEvent> DrainHostEvents(
        BookingPage page,
        string correlationId
    )
    {
        var events = page
            .DomainEvents.OfType<BookingPageHostChangedDomainEvent>()
            .Select(e => BookingPageHostChangedDomainEventHandler.ToIntegration(e, page.Version, correlationId))
            .ToList();
        page.ClearDomainEvents();
        return events;
    }
}
