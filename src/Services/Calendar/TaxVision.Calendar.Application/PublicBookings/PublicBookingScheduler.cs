using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using BuildingBlocks.TimeZones;
using TaxVision.Calendar.Application.Appointments.Abstractions;
using TaxVision.Calendar.Application.Appointments.Commands;
using TaxVision.Calendar.Application.Availability.Abstractions;
using TaxVision.Calendar.Application.Availability.Queries;
using TaxVision.Calendar.Application.Office.Abstractions;
using TaxVision.Calendar.Application.PublicBookings.Abstractions;
using TaxVision.Calendar.Application.Types.Abstractions;
using TaxVision.Calendar.Domain.Appointments;
using TaxVision.Calendar.Domain.Booking;
using TaxVision.Calendar.Domain.PublicBookings;
using TaxVision.Calendar.Domain.Scheduling;
using TaxVision.Calendar.Domain.Types;
using TaxVision.Calendar.Domain.ValueObjects;

namespace TaxVision.Calendar.Application.PublicBookings;

/// <summary>
/// La única fuente de "qué horario se puede reservar" en una página pública: la lista, la retención, la
/// confirmación y el cambio de hora usan esto mismo. Los horarios salen de la disponibilidad de cada
/// anfitrión (como en el portal) menos las retenciones vigentes de otros visitantes.
/// </summary>
public sealed class PublicBookingScheduler(
    IAppointmentRepository appointments,
    IAvailabilityRepository availability,
    IAppointmentTypeRepository types,
    IOfficeScheduleRepository offices,
    IOrganizerScheduleLock scheduleLock,
    IPublicBookingRepository bookings,
    IUnitOfWork unitOfWork
)
{
    /// <summary>El tipo de la página, si sigue usable (activo, presencial y bloqueante).</summary>
    public async Task<AppointmentType?> TypeOfAsync(BookingPage page, CancellationToken ct)
    {
        var type = await types.GetByIdAsync(page.TenantId, page.AppointmentTypeId, ct);
        return type.IsSuccess && BookingPage.IsUsableType(type.Value) ? type.Value : null;
    }

    /// <summary>Los comienzos ofrecidos en el rango con cualquier anfitrión, sin repetir y en orden.</summary>
    public async Task<IReadOnlyList<DateTime>> ListStartsAsync(
        BookingPage page,
        AppointmentType type,
        DateTime fromUtc,
        DateTime toUtc,
        DateTime nowUtc,
        CancellationToken ct
    )
    {
        var holds = await bookings.ListHoldsAsync(page.TenantId, fromUtc.AddDays(-1), toUtc.AddDays(1), nowUtc, ct);
        var starts = new SortedSet<DateTime>();
        foreach (var host in page.ActiveHosts)
        {
            foreach (
                var start in await HostStartsAsync(
                    page,
                    type,
                    host.UserId,
                    fromUtc,
                    toUtc,
                    nowUtc,
                    holds,
                    null,
                    null,
                    ct
                )
            )
                starts.Add(start);
        }
        return [.. starts];
    }

    /// <summary>
    /// Toma el horario con un anfitrión: el preferido si está libre; si no, el libre con menos demos confirmadas en
    /// la ventana de carga de la página (DV2-06), y a igual carga el primero por orden. Bloquea a cada anfitrión en el
    /// orden estable de la página (dos solicitudes nunca se esperan en cruz) y revisa con el candado tomado. Null si
    /// nadie lo cubre.
    /// </summary>
    public async Task<Guid?> ClaimHostAsync(
        BookingPage page,
        AppointmentType type,
        DateTime startUtc,
        Guid? preferredHostId,
        Guid? excludeBookingId,
        Guid? excludeAppointmentId,
        DateTime nowUtc,
        CancellationToken ct
    )
    {
        var free = new List<Guid>();
        foreach (var host in page.ActiveHosts)
        {
            await scheduleLock.AcquireAsync(page.TenantId, host.UserId, ct);
            var holds = await bookings.ListHoldsAsync(
                page.TenantId,
                startUtc.AddDays(-1),
                startUtc.AddDays(1),
                nowUtc,
                ct
            );
            var starts = await HostStartsAsync(
                page,
                type,
                host.UserId,
                startUtc.AddHours(-12),
                startUtc.AddHours(12),
                nowUtc,
                holds,
                excludeBookingId,
                excludeAppointmentId,
                ct
            );
            if (!starts.Contains(startUtc))
                continue;
            if (host.UserId == preferredHostId)
                return await ReleaseStaleHoldsAsync(page.TenantId, host.UserId, startUtc, nowUtc, ct);
            free.Add(host.UserId);
        }
        return await LeastLoadedAsync(page, free, nowUtc, ct) is { } chosen
            ? await ReleaseStaleHoldsAsync(page.TenantId, chosen, startUtc, nowUtc, ct)
            : null;
    }

    /// <summary>V2-F7-L06: los comienzos que ese anfitrión ofrece en el rango (para el horario efectivo de la consola).</summary>
    public async Task<IReadOnlyList<DateTime>> HostFreeStartsAsync(
        BookingPage page,
        AppointmentType type,
        Guid hostUserId,
        DateTime fromUtc,
        DateTime toUtc,
        DateTime nowUtc,
        CancellationToken ct
    )
    {
        var holds = await bookings.ListHoldsAsync(page.TenantId, fromUtc.AddDays(-1), toUtc.AddDays(1), nowUtc, ct);
        return await HostStartsAsync(page, type, hostUserId, fromUtc, toUtc, nowUtc, holds, null, null, ct);
    }

    /// <summary>
    /// Quiénes de <paramref name="candidates"/> están libres a esa hora, en ese orden, sin candados ni guardados:
    /// lo usa la vista previa del traspaso.
    /// </summary>
    public async Task<IReadOnlyList<Guid>> FreeHostsAsync(
        BookingPage page,
        AppointmentType type,
        IReadOnlyList<Guid> candidates,
        DateTime startUtc,
        DateTime nowUtc,
        CancellationToken ct
    )
    {
        var holds = await bookings.ListHoldsAsync(page.TenantId, startUtc.AddDays(-1), startUtc.AddDays(1), nowUtc, ct);
        var free = new List<Guid>();
        foreach (var candidate in candidates)
        {
            var starts = await HostStartsAsync(
                page,
                type,
                candidate,
                startUtc.AddHours(-12),
                startUtc.AddHours(12),
                nowUtc,
                holds,
                null,
                null,
                ct
            );
            if (starts.Contains(startUtc))
                free.Add(candidate);
        }
        return free;
    }

    /// <summary>
    /// El de menos demos confirmadas en los próximos <see cref="BookingPage.LoadWindowDays"/> días; la lista ya viene en
    /// el orden de la página, así que el empate lo gana el primero (SortOrder).
    /// </summary>
    public async Task<Guid?> LeastLoadedAsync(
        BookingPage page,
        IReadOnlyList<Guid> candidates,
        DateTime nowUtc,
        CancellationToken ct
    )
    {
        if (candidates.Count <= 1)
            return candidates.Count == 0 ? null : candidates[0];
        var load = await bookings.CountConfirmedByHostAsync(
            page.TenantId,
            nowUtc,
            nowUtc.AddDays(page.LoadWindowDays),
            ct
        );
        Guid? best = null;
        var bestLoad = int.MaxValue;
        foreach (var candidate in candidates)
        {
            var count = load.GetValueOrDefault(candidate);
            if (count < bestLoad)
                (best, bestLoad) = (candidate, count);
        }
        return best;
    }

    /// <summary>
    /// Cierra las retenciones ya vencidas del anfitrión en ese horario. El índice único las sigue contando hasta
    /// que alguien las cierre, y la nueva chocaría con ellas. Se guarda ya, con el candado tomado: el orden de las
    /// sentencias de un mismo SaveChanges no está garantizado.
    /// </summary>
    private async Task<Guid> ReleaseStaleHoldsAsync(
        Guid tenantId,
        Guid hostId,
        DateTime startUtc,
        DateTime nowUtc,
        CancellationToken ct
    )
    {
        var stale = await bookings.ListExpiredHoldsAsync(tenantId, hostId, startUtc, nowUtc, ct);
        foreach (var hold in stale)
            hold.Expire(nowUtc);
        if (stale.Count > 0)
            await unitOfWork.SaveChangesAsync(ct);
        return hostId;
    }

    /// <summary>Crea la cita del anfitrión con el visitante y confirma la reserva. Devuelve el token de gestión.</summary>
    public async Task<Result<string>> ConfirmAsync(
        BookingPage page,
        PublicBooking booking,
        DateTime nowUtc,
        CancellationToken ct
    )
    {
        var type = await TypeOfAsync(page, ct);
        if (type is null)
            return Result.Failure<string>(PublicBookingErrors.NotFound);
        var hostId = await ClaimHostAsync(
            page,
            type,
            booking.SlotStartUtc,
            booking.HostUserId,
            booking.Id,
            null,
            nowUtc,
            ct
        );
        if (hostId is not { } host || page.FindActiveHost(host) is not { } pageHost)
            return Result.Failure<string>(PublicBookingErrors.SlotTaken);

        var appointment = await BuildAppointmentAsync(page, booking, pageHost, type, nowUtc, ct);
        if (appointment.IsFailure)
            return Result.Failure<string>(appointment.Error);
        var conflicts = await ConflictProbe.CheckAsync(appointment.Value, type, appointments, availability, ct);
        if (conflicts.IsFailure)
            return Result.Failure<string>(PublicBookingErrors.SlotTaken);

        // La reserva primero: si no puede confirmarse, la cita no se agrega y nada cambia.
        var token = booking.Confirm(host, appointment.Value.Id, nowUtc);
        if (token.IsSuccess)
            appointments.Add(appointment.Value);
        return token;
    }

    /// <summary>
    /// Mueve la demo confirmada (la reserva y su cita juntas). Sin <paramref name="staffUserId"/> la mueve el
    /// visitante; con él, el equipo, y queda su motivo. Devuelve el token de gestión nuevo.
    /// </summary>
    public async Task<Result<string>> MoveAsync(
        BookingPage page,
        PublicBooking booking,
        Appointment appointment,
        DateTime startUtc,
        DateTime nowUtc,
        CancellationToken ct,
        Guid? staffUserId = null,
        string? reason = null,
        bool bySystem = false
    )
    {
        // Las dos se revisan antes de tocar ninguna: Wolverine guarda aunque el handler devuelva un error.
        var canChange = appointment.CanChangeFromPublicPage();
        if (canChange.IsFailure)
            return Result.Failure<string>(canChange.Error);
        var bookingCanChange = booking.CanBeChanged(nowUtc);
        if (bookingCanChange.IsFailure)
            return Result.Failure<string>(bookingCanChange.Error);
        var type = await TypeOfAsync(page, ct);
        if (type is null)
            return Result.Failure<string>(PublicBookingErrors.NotFound);
        var hostId = await ClaimHostAsync(
            page,
            type,
            startUtc,
            booking.HostUserId,
            booking.Id,
            appointment.Id,
            nowUtc,
            ct
        );
        if (hostId is not { } host || page.FindActiveHost(host) is not { } pageHost)
            return Result.Failure<string>(PublicBookingErrors.SlotTaken);

        var zone = await PublicBookingEvents.HostTimeZoneAsync(page, host, booking.VisitorTimeZone, availability, ct);
        var timing = EventTiming.PointInTimeOf(startUtc, startUtc.AddMinutes(booking.DurationMinutes), zone);
        var location = Location.Create(pageHost.MeetingUrl);
        if (timing.IsFailure || location.IsFailure)
            return Result.Failure<string>(PublicBookingErrors.SlotTaken);

        var token = staffUserId is { } staff
            ? booking.RescheduleByStaff(startUtc, host, reason, nowUtc)
            : booking.RescheduleByVisitor(startUtc, host, nowUtc);
        if (token.IsFailure)
            return token;
        var moved = staffUserId is { } actor
            ? appointment.RescheduleByPublicPageStaff(timing.Value, actor, nowUtc, host, location.Value, bySystem)
            : appointment.RescheduleByExternalRequester(timing.Value, nowUtc, host, location.Value);
        return moved.IsFailure ? Result.Failure<string>(moved.Error) : token;
    }

    /// <summary>
    /// V2-F7-L05: la demo confirmada pasa a ese anfitrión a la misma hora, solo si está libre (sin forzar): se bloquea
    /// a ese anfitrión y se revisa con el candado tomado. La reserva y su cita cambian juntas; el token rota.
    /// </summary>
    /// <summary>
    /// A quién se puede pasar la demo: anfitriones activos de la página (sin el actual ni los pausados) libres a esa
    /// hora, con la misma regla que valida <see cref="ReassignAsync"/>. Sin candados: es para elegir.
    /// </summary>
    public async Task<IReadOnlyList<BookingPageHost>> ReassignCandidatesAsync(
        BookingPage page,
        PublicBooking booking,
        DateTime nowUtc,
        CancellationToken ct
    )
    {
        var type = await TypeOfAsync(page, ct);
        if (type is null || booking.CanBeChanged(nowUtc).IsFailure)
            return [];
        var start = booking.SlotStartUtc;
        var holds = await bookings.ListHoldsAsync(page.TenantId, start.AddDays(-1), start.AddDays(1), nowUtc, ct);
        var free = new List<BookingPageHost>();
        foreach (
            var host in page
                .ActiveHosts.Where(h => h.UserId != booking.HostUserId && !h.IsPaused)
                .OrderBy(h => h.SortOrder)
        )
            if (await IsFreeForAsync(page, type, booking, booking.AppointmentId, host.UserId, holds, nowUtc, ct))
                free.Add(host);
        return free;
    }

    // Libre para quedarse con esa demo a su hora: la propia demo y su cita no cuentan como ocupado.
    private async Task<bool> IsFreeForAsync(
        BookingPage page,
        AppointmentType type,
        PublicBooking booking,
        Guid? appointmentId,
        Guid hostUserId,
        IReadOnlyList<PublicBooking> holds,
        DateTime nowUtc,
        CancellationToken ct
    )
    {
        var start = booking.SlotStartUtc;
        var starts = await HostStartsAsync(
            page,
            type,
            hostUserId,
            start.AddHours(-12),
            start.AddHours(12),
            nowUtc,
            holds,
            booking.Id,
            appointmentId,
            ct
        );
        return starts.Contains(start);
    }

    public async Task<Result<string>> ReassignAsync(
        BookingPage page,
        PublicBooking booking,
        Appointment appointment,
        Guid toHostUserId,
        Guid staffUserId,
        string? reason,
        DateTime nowUtc,
        CancellationToken ct
    )
    {
        // Las dos se revisan antes de tocar ninguna: Wolverine guarda aunque el handler devuelva un error.
        var canChange = appointment.CanChangeFromPublicPage();
        if (canChange.IsFailure)
            return Result.Failure<string>(canChange.Error);
        var bookingCanChange = booking.CanBeChanged(nowUtc);
        if (bookingCanChange.IsFailure)
            return Result.Failure<string>(bookingCanChange.Error);
        if (toHostUserId == booking.HostUserId || page.FindActiveHost(toHostUserId) is not { } pageHost)
            return Result.Failure<string>(PublicBookingErrors.HostNotFree);
        var type = await TypeOfAsync(page, ct);
        if (type is null)
            return Result.Failure<string>(PublicBookingErrors.NotFound);

        var start = booking.SlotStartUtc;
        await scheduleLock.AcquireAsync(page.TenantId, toHostUserId, ct);
        var holds = await bookings.ListHoldsAsync(page.TenantId, start.AddDays(-1), start.AddDays(1), nowUtc, ct);
        if (!await IsFreeForAsync(page, type, booking, appointment.Id, toHostUserId, holds, nowUtc, ct))
            return Result.Failure<string>(PublicBookingErrors.HostNotFree);
        await ReleaseStaleHoldsAsync(page.TenantId, toHostUserId, start, nowUtc, ct);

        var zone = await PublicBookingEvents.HostTimeZoneAsync(
            page,
            toHostUserId,
            booking.VisitorTimeZone,
            availability,
            ct
        );
        var timing = EventTiming.PointInTimeOf(start, start.AddMinutes(booking.DurationMinutes), zone);
        var location = Location.Create(pageHost.MeetingUrl);
        if (timing.IsFailure || location.IsFailure)
            return Result.Failure<string>(PublicBookingErrors.HostNotFree);

        var token = booking.RescheduleByStaff(start, toHostUserId, reason, nowUtc);
        if (token.IsFailure)
            return token;
        var moved = appointment.RescheduleByPublicPageStaff(
            timing.Value,
            staffUserId,
            nowUtc,
            toHostUserId,
            location.Value
        );
        return moved.IsFailure ? Result.Failure<string>(moved.Error) : token;
    }

    /// <summary>
    /// La demo «para reprogramar» toma la hora que eligió con un anfitrión libre y una cita nueva (la del anfitrión
    /// anterior se canceló al traspasar). Devuelve el token de gestión nuevo.
    /// </summary>
    public async Task<Result<string>> RebookAsync(
        BookingPage page,
        PublicBooking booking,
        DateTime startUtc,
        DateTime nowUtc,
        CancellationToken ct
    )
    {
        var allowed = booking.CanRebook(nowUtc);
        if (allowed.IsFailure)
            return Result.Failure<string>(allowed.Error);
        var type = await TypeOfAsync(page, ct);
        if (type is null)
            return Result.Failure<string>(PublicBookingErrors.NotFound);
        var hostId = await ClaimHostAsync(page, type, startUtc, null, booking.Id, null, nowUtc, ct);
        if (hostId is not { } host || page.FindActiveHost(host) is not { } pageHost)
            return Result.Failure<string>(PublicBookingErrors.SlotTaken);

        var appointment = await BuildAppointmentAsync(page, booking, pageHost, type, nowUtc, ct, startUtc);
        if (appointment.IsFailure)
            return Result.Failure<string>(appointment.Error);
        var conflicts = await ConflictProbe.CheckAsync(appointment.Value, type, appointments, availability, ct);
        if (conflicts.IsFailure)
            return Result.Failure<string>(PublicBookingErrors.SlotTaken);

        var token = booking.Rebook(startUtc, host, appointment.Value.Id, nowUtc);
        if (token.IsSuccess)
            appointments.Add(appointment.Value);
        return token;
    }

    private async Task<Result<Appointment>> BuildAppointmentAsync(
        BookingPage page,
        PublicBooking booking,
        BookingPageHost host,
        AppointmentType type,
        DateTime nowUtc,
        CancellationToken ct,
        DateTime? startUtc = null
    )
    {
        var start = startUtc ?? booking.SlotStartUtc;
        var zone = await PublicBookingEvents.HostTimeZoneAsync(
            page,
            host.UserId,
            booking.VisitorTimeZone,
            availability,
            ct
        );
        var timing = EventTiming.PointInTimeOf(start, start.AddMinutes(booking.DurationMinutes), zone);
        var visitor = AttendeeSnapshot.Create(booking.Name, booking.Email);
        var location = Location.Create(host.MeetingUrl);
        var title = AppointmentTitle.Create(Truncate($"{type.Name} · {booking.Company}", AppointmentTitle.MaxLength));
        if (timing.IsFailure || visitor.IsFailure || location.IsFailure || title.IsFailure)
            return Result.Failure<Appointment>(PublicBookingErrors.RequestInvalid);

        // Sin el anfitrión como asistente: sus avisos son los de la demo, no los genéricos de la cita.
        return Appointment.Schedule(
            page.TenantId,
            title.Value,
            timing.Value,
            type.Id,
            host.UserId,
            nowUtc,
            description: "Booked online from the public demo page.",
            location: location.Value,
            attendees:
            [
                new InitialAttendee(AttendeeKind.External, null, null, visitor.Value, IsRequired: true, Accepted: true),
            ],
            bookingPageId: page.Id
        );
    }

    private async Task<List<DateTime>> HostStartsAsync(
        BookingPage page,
        AppointmentType type,
        Guid hostId,
        DateTime fromUtc,
        DateTime toUtc,
        DateTime nowUtc,
        IReadOnlyList<PublicBooking> holds,
        Guid? excludeBookingId,
        Guid? excludeAppointmentId,
        CancellationToken ct
    )
    {
        var from = Max(fromUtc, nowUtc.AddMinutes(page.MinNoticeMinutes));
        // P23: el último día reservable llega a la medianoche local del anfitrión, no a la hora de ahora.
        var hostZone = await PublicBookingEvents.HostTimeZoneAsync(page, hostId, IanaTimeZone.UtcId, availability, ct);
        var to = Min(toUtc, BookingHorizon.EndUtc(nowUtc, page.MaxDaysAhead, hostZone));
        if (to <= from)
            return [];

        var free = await GetAvailabilityHandler.Handle(
            new GetAvailabilityQuery(page.TenantId, hostId, from, to, type.Id)
            {
                BufferMinutes = page.BufferMinutes,
                ExcludeAppointmentId = excludeAppointmentId,
            },
            appointments,
            availability,
            types,
            offices,
            ct
        );
        if (free.IsFailure)
            return [];

        var windows = new List<TimeSlot>();
        foreach (var slot in free.Value)
            windows.Add(new TimeSlot(slot.StartUtc, slot.EndUtc));

        var starts = new List<DateTime>();
        foreach (var slot in BookingSlots.Plan(windows, type.DefaultDuration, page.SlotStepMinutes))
        {
            if (!IsHeld(slot, hostId, holds, excludeBookingId, page.BufferMinutes))
                starts.Add(slot.StartUtc);
        }
        return starts;
    }

    /// <summary>Otro visitante retiene ese horario (con el margen de la página) del mismo anfitrión.</summary>
    private static bool IsHeld(
        TimeSlot slot,
        Guid hostId,
        IReadOnlyList<PublicBooking> holds,
        Guid? excludeBookingId,
        int bufferMinutes
    )
    {
        foreach (var hold in holds)
        {
            if (hold.HostUserId != hostId || hold.Id == excludeBookingId)
                continue;
            var heldFrom = hold.SlotStartUtc.AddMinutes(-bufferMinutes);
            var heldTo = hold.SlotStartUtc.AddMinutes(hold.DurationMinutes + bufferMinutes);
            if (slot.StartUtc < heldTo && slot.EndUtc > heldFrom)
                return true;
        }
        return false;
    }

    private static string Truncate(string value, int max) => value.Length <= max ? value : value[..max];

    private static DateTime Max(DateTime a, DateTime b) => a > b ? a : b;

    private static DateTime Min(DateTime a, DateTime b) => a < b ? a : b;
}
