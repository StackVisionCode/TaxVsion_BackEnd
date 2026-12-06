using BuildingBlocks.Persistence;
using TaxVision.Calendar.Application.Appointments.Abstractions;
using TaxVision.Calendar.Application.PublicBookings.Abstractions;
using TaxVision.Calendar.Domain.PublicBookings;
using Wolverine;

namespace TaxVision.Calendar.Application.PublicBookings;

/// <summary>Cuántas demos futuras pasaron a otro anfitrión y cuántas quedaron «para reprogramar».</summary>
public sealed record HostHandoverResult(int Moved, int NeedsReschedule);

/// <summary>Qué pasaría con una demo: solo ids, horario y destino; nada del prospecto.</summary>
public sealed record HostHandoverPreviewItem(
    Guid BookingId,
    DateTime SlotStartUtc,
    int DurationMinutes,
    string Outcome,
    Guid? ToHostUserId
);

public sealed record HostHandoverPreview(
    IReadOnlyList<HostHandoverPreviewItem> Items,
    int Moved,
    int NeedsReschedule,
    int Kept
);

/// <summary>Destino de cada demo en el traspaso.</summary>
public static class HostHandoverOutcome
{
    public const string Moved = "Moved";
    public const string NeedsReschedule = "NeedsReschedule";
    public const string Kept = "Kept";
}

/// <summary>
/// El único traspaso de demos de un anfitrión que deja de atender: quitarlo de una página, pausarlo, su baja y su
/// retiro. Cada demo futura suya pasa al anfitrión libre con menos carga a la misma hora; si no hay ninguno queda
/// «para reprogramar» (DV2-07): su cita se cancela y el visitante recibe un enlace para elegir otra hora antes del
/// plazo de la página. Una reserva por guardado. Repetir no hace nada: lo ya traspasado no es del anfitrión.
/// El bus llega por parámetro: es el del handler, con su outbox.
/// </summary>
public sealed class PublicBookingHostHandover(
    IBookingPageRepository pages,
    IPublicBookingRepository bookings,
    IAppointmentRepository appointments,
    PublicBookingScheduler scheduler,
    PublicBookingNotices notices,
    IUnitOfWork unitOfWork
)
{
    private const string HostChanged = "Your demo host changed.";
    private const string HostUnavailable = "Your demo host is no longer available.";

    /// <summary>Baja o retiro: deja de atender en todas sus páginas (la que se queda sin anfitriones se apaga).</summary>
    public async Task<HostHandoverResult> RemoveHostAsync(
        Guid tenantId,
        Guid hostUserId,
        Guid actor,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var now = DateTime.UtcNow;
        foreach (var page in await pages.ListByActiveHostAsync(tenantId, hostUserId, ct))
            page.RemoveHostOnOffboarding(hostUserId, now);
        await unitOfWork.SaveChangesAsync(ct);
        return await HandOverUpcomingAsync(tenantId, hostUserId, null, actor, bus, ct);
    }

    /// <summary>Las demos futuras del anfitrión (de una página o de todas), ya fuera de la lista de quienes atienden.</summary>
    public async Task<HostHandoverResult> HandOverUpcomingAsync(
        Guid tenantId,
        Guid hostUserId,
        Guid? pageId,
        Guid actor,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var now = DateTime.UtcNow;
        var (moved, needsReschedule) = (0, 0);
        foreach (var booking in await UpcomingAsync(tenantId, hostUserId, pageId, now, ct))
        {
            var page = await pages.GetByIdAsync(booking.TenantId, booking.BookingPageId, ct);
            if (page is null)
                continue;
            if (await HandOverAsync(page, booking, actor, now, bus, ct))
                moved++;
            else if (await MarkNeedsRescheduleAsync(page, booking, actor, now, bus, ct))
                needsReschedule++;
        }
        return new HostHandoverResult(moved, needsReschedule);
    }

    /// <summary>
    /// Lo que haría el traspaso en esa página, sin candados, sin guardar y sin avisos. Simula en orden de horario:
    /// cada demo repartida suma a la carga de su destino y ocupa su hora.
    /// </summary>
    public async Task<HostHandoverPreview> PreviewAsync(
        BookingPage page,
        Guid hostUserId,
        HostUpcomingPolicy policy,
        CancellationToken ct
    )
    {
        var now = DateTime.UtcNow;
        var upcoming = await UpcomingAsync(page.TenantId, hostUserId, page.Id, now, ct);
        if (policy == HostUpcomingPolicy.Keep)
            return Summary([.. upcoming.Select(b => Item(b, HostHandoverOutcome.Kept, null))]);

        var type = await scheduler.TypeOfAsync(page, ct);
        var candidates = page.ActiveHosts.Where(h => h.UserId != hostUserId).Select(h => h.UserId).ToList();
        var load = new Dictionary<Guid, int>(
            await bookings.CountConfirmedByHostAsync(page.TenantId, now, now.AddDays(page.LoadWindowDays), ct)
        );
        var planned = new List<(Guid Host, DateTime From, DateTime To)>();
        var items = new List<HostHandoverPreviewItem>();
        foreach (var booking in upcoming)
        {
            var from = booking.SlotStartUtc.AddMinutes(-page.BufferMinutes);
            var to = booking.SlotEndUtc.AddMinutes(page.BufferMinutes);
            var free = type is null
                ? []
                : await scheduler.FreeHostsAsync(page, type, candidates, booking.SlotStartUtc, now, ct);
            Guid? chosen = null;
            foreach (var host in free)
            {
                if (planned.Any(p => p.Host == host && p.From < to && p.To > from))
                    continue;
                if (chosen is null || load.GetValueOrDefault(host) < load.GetValueOrDefault(chosen.Value))
                    chosen = host;
            }
            if (chosen is { } target)
            {
                load[target] = load.GetValueOrDefault(target) + 1;
                planned.Add((target, from, to));
                items.Add(Item(booking, HostHandoverOutcome.Moved, target));
            }
            else
                items.Add(Item(booking, HostHandoverOutcome.NeedsReschedule, null));
        }
        return Summary(items);
    }

    private async Task<List<PublicBooking>> UpcomingAsync(
        Guid tenantId,
        Guid hostUserId,
        Guid? pageId,
        DateTime now,
        CancellationToken ct
    ) =>
        [
            .. (await bookings.ListUpcomingByHostAsync(tenantId, hostUserId, now, ct))
                .Where(b => pageId is not { } only || b.BookingPageId == only)
                .OrderBy(b => b.SlotStartUtc),
        ];

    /// <summary>A otro anfitrión libre a la misma hora. El enlace de gestión rota y va en el correo del cambio.</summary>
    private async Task<bool> HandOverAsync(
        BookingPage page,
        PublicBooking booking,
        Guid actor,
        DateTime now,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        if (booking.AppointmentId is not { } appointmentId)
            return false;
        var appointment = await appointments.GetByIdAsync(booking.TenantId, appointmentId, ct);
        if (appointment.IsFailure)
            return false;

        var start = booking.SlotStartUtc;
        var previousHost = booking.HostUserId;
        var token = await scheduler.MoveAsync(
            page,
            booking,
            appointment.Value,
            start,
            now,
            ct,
            actor,
            HostChanged,
            bySystem: true
        );
        if (token.IsFailure)
            return false;
        await unitOfWork.SaveChangesAsync(ct);
        // El anterior se entera si sigue en la página (pausado); al que se fue no le queda correo de anfitrión.
        await bus.PublishAsync(
            await notices.RescheduledAsync(
                page,
                booking,
                start,
                PublicBookingActor.Staff,
                HostChanged,
                token.Value,
                ct,
                previousHostUserId: previousHost
            )
        );
        return true;
    }

    /// <summary>
    /// Nadie libre a esa hora: queda «para reprogramar» con el plazo de la página. La cita del anfitrión que se va se
    /// cancela (la hora nueva trae una cita nueva) y el visitante recibe el enlace para elegir otra hora.
    /// </summary>
    private async Task<bool> MarkNeedsRescheduleAsync(
        BookingPage page,
        PublicBooking booking,
        Guid actor,
        DateTime now,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var token = booking.MarkNeedsReschedule(now.AddHours(page.RescheduleDeadlineHours), now);
        if (token.IsFailure)
            return false;
        if (booking.AppointmentId is { } appointmentId)
        {
            var appointment = await appointments.GetByIdAsync(booking.TenantId, appointmentId, ct);
            if (appointment.IsSuccess && appointment.Value.CanChangeFromPublicPage().IsSuccess)
                appointment.Value.CancelByPublicPageStaff(
                    actor == Guid.Empty ? booking.HostUserId : actor,
                    HostUnavailable,
                    now,
                    bySystem: true
                );
        }
        await unitOfWork.SaveChangesAsync(ct);
        await bus.PublishAsync(notices.NeedsReschedule(page, booking, token.Value));
        return true;
    }

    private static HostHandoverPreviewItem Item(PublicBooking booking, string outcome, Guid? to) =>
        new(booking.Id, booking.SlotStartUtc, booking.DurationMinutes, outcome, to);

    private static HostHandoverPreview Summary(IReadOnlyList<HostHandoverPreviewItem> items) =>
        new(
            items,
            items.Count(i => i.Outcome == HostHandoverOutcome.Moved),
            items.Count(i => i.Outcome == HostHandoverOutcome.NeedsReschedule),
            items.Count(i => i.Outcome == HostHandoverOutcome.Kept)
        );
}
