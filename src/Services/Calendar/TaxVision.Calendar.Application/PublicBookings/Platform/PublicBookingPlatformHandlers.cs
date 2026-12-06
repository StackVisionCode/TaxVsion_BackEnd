using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using TaxVision.Calendar.Application.Appointments.Abstractions;
using TaxVision.Calendar.Application.Platform;
using TaxVision.Calendar.Application.PublicBookings.Abstractions;
using TaxVision.Calendar.Domain.PublicBookings;
using Wolverine;

namespace TaxVision.Calendar.Application.PublicBookings.Platform;

// El equipo de la plataforma atiende las reservas. La reserva y su cita cambian juntas: la cita de una
// página pública no se toca por la vía normal del CRM (ManagedByPublicPage).

/// <summary>Registro de una acción sobre la reserva: estado y horario, nunca datos del prospecto.</summary>
internal static class PlatformBookings
{
    public static Result<PlatformOperatorActionRecordedIntegrationEvent?> Audit(
        PlatformOperatorStamp? stamp,
        string action,
        PublicBooking booking,
        object after,
        string? reason = null,
        object? before = null
    ) =>
        CalendarOperatorAudit.Build(
            stamp,
            action,
            CalendarOperatorAudit.PublicBookingResource,
            booking.Id.ToString(),
            before ?? new { status = booking.Status.ToString() },
            after,
            reason
        );
}

/// <summary>Cancela la demo y su cita; el visitante recibe el aviso con el .ics de cancelación.</summary>
public static class StaffCancelPublicBookingHandler
{
    public static async Task<Result<PublicBookingAdminItem>> Handle(
        StaffCancelPublicBookingCommand command,
        IPublicBookingRepository bookings,
        IBookingPageRepository pages,
        IAppointmentRepository appointments,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var now = DateTime.UtcNow;
        var booking = await bookings.GetByIdAsync(command.TenantId, command.BookingId, ct);
        var page = booking is null ? null : await pages.GetByIdAsync(booking.TenantId, booking.BookingPageId, ct);
        if (booking?.AppointmentId is not { } appointmentId || page is null)
            return Result.Failure<PublicBookingAdminItem>(PublicBookingErrors.NotFound);
        var appointment = await appointments.GetByIdAsync(booking.TenantId, appointmentId, ct);
        if (appointment.IsFailure)
            return Result.Failure<PublicBookingAdminItem>(PublicBookingErrors.NotFound);

        // «Para reprogramar»: su cita ya se canceló al traspasar; solo se cancela la reserva.
        var awaitingNewTime = booking.Status == PublicBookingStatus.NeedsReschedule;
        // La cita se revisa antes de tocar la reserva: Wolverine guarda aunque el handler devuelva un error.
        var canChange = awaitingNewTime ? Result.Success() : appointment.Value.CanChangeFromPublicPage();
        if (canChange.IsFailure)
            return Result.Failure<PublicBookingAdminItem>(canChange.Error);
        var audit = PlatformBookings.Audit(
            command.Operator,
            CalendarOperatorAudit.PublicBookingCancelled,
            booking,
            new { status = PublicBookingStatus.Cancelled.ToString() },
            command.Reason
        );
        if (audit.IsFailure)
            return Result.Failure<PublicBookingAdminItem>(audit.Error);
        var cancelled = booking.CancelByStaff(command.UserId, command.Reason, now);
        if (cancelled.IsFailure)
            return Result.Failure<PublicBookingAdminItem>(cancelled.Error);
        if (!awaitingNewTime)
            appointment.Value.CancelByPublicPageStaff(command.UserId, command.Reason, now);

        await unitOfWork.SaveChangesAsync(ct);
        await CalendarOperatorAudit.PublishAsync(bus, audit.Value);
        return Result.Success(PlatformViews.Booking(page, booking));
    }
}

/// <summary>Mueve la demo y su cita con las mismas reglas de horario que el visitante; el enlace de gestión rota.</summary>
public static class StaffReschedulePublicBookingHandler
{
    public static async Task<Result<PublicBookingAdminItem>> Handle(
        StaffReschedulePublicBookingCommand command,
        IPublicBookingRepository bookings,
        IBookingPageRepository pages,
        IAppointmentRepository appointments,
        PublicBookingScheduler scheduler,
        PublicBookingNotices notices,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var now = DateTime.UtcNow;
        var booking = await bookings.GetByIdAsync(command.TenantId, command.BookingId, ct);
        var page = booking is null ? null : await pages.GetByIdAsync(booking.TenantId, booking.BookingPageId, ct);
        if (booking?.AppointmentId is not { } appointmentId || page is null)
            return Result.Failure<PublicBookingAdminItem>(PublicBookingErrors.NotFound);
        var appointment = await appointments.GetByIdAsync(booking.TenantId, appointmentId, ct);
        if (appointment.IsFailure)
            return Result.Failure<PublicBookingAdminItem>(PublicBookingErrors.NotFound);

        var previous = booking.SlotStartUtc;
        var audit = PlatformBookings.Audit(
            command.Operator,
            CalendarOperatorAudit.PublicBookingRescheduled,
            booking,
            new { slotStartUtc = command.SlotStartUtc },
            command.Reason,
            new { slotStartUtc = previous }
        );
        if (audit.IsFailure)
            return Result.Failure<PublicBookingAdminItem>(audit.Error);
        // «Para reprogramar»: el equipo le elige la hora; es una demo confirmada nueva para las dos partes.
        if (booking.Status == PublicBookingStatus.NeedsReschedule)
        {
            var rebooked = await scheduler.RebookAsync(page, booking, command.SlotStartUtc, now, ct);
            if (rebooked.IsFailure)
                return Result.Failure<PublicBookingAdminItem>(rebooked.Error);
            await unitOfWork.SaveChangesAsync(ct);
            await bus.PublishAsync(await notices.ConfirmedAsync(page, booking, rebooked.Value, ct));
            await CalendarOperatorAudit.PublishAsync(bus, audit.Value);
            return Result.Success(PlatformViews.Booking(page, booking));
        }
        var moved = await scheduler.MoveAsync(
            page,
            booking,
            appointment.Value,
            command.SlotStartUtc,
            now,
            ct,
            staffUserId: command.UserId,
            reason: command.Reason
        );
        if (moved.IsFailure)
            return Result.Failure<PublicBookingAdminItem>(moved.Error);

        await unitOfWork.SaveChangesAsync(ct);
        await bus.PublishAsync(
            await notices.RescheduledAsync(
                page,
                booking,
                previous,
                PublicBookingActor.Staff,
                command.Reason,
                moved.Value,
                ct
            )
        );
        await CalendarOperatorAudit.PublishAsync(bus, audit.Value);
        return Result.Success(PlatformViews.Booking(page, booking));
    }
}

/// <summary>
/// V2-F7-L05: pasa la demo a otro anfitrión a la misma hora, solo si está libre. El prospecto recibe el enlace nuevo
/// y los dos anfitriones se enteran (el nuevo, del cambio; el anterior, de que ya no la da).
/// </summary>
public static class ReassignPublicBookingHandler
{
    public static async Task<Result<PublicBookingAdminItem>> Handle(
        ReassignPublicBookingCommand command,
        IPublicBookingRepository bookings,
        IBookingPageRepository pages,
        IAppointmentRepository appointments,
        PublicBookingScheduler scheduler,
        PublicBookingNotices notices,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        if (!BookingPage.IsValidReason(command.Reason))
            return Result.Failure<PublicBookingAdminItem>(BookingPageErrors.ReasonInvalid);
        var now = DateTime.UtcNow;
        var booking = await bookings.GetByIdAsync(command.TenantId, command.BookingId, ct);
        var page = booking is null ? null : await pages.GetByIdAsync(booking.TenantId, booking.BookingPageId, ct);
        if (booking?.AppointmentId is not { } appointmentId || page is null)
            return Result.Failure<PublicBookingAdminItem>(PublicBookingErrors.NotFound);
        var appointment = await appointments.GetByIdAsync(booking.TenantId, appointmentId, ct);
        if (appointment.IsFailure)
            return Result.Failure<PublicBookingAdminItem>(PublicBookingErrors.NotFound);

        var previous = booking.HostUserId;
        var audit = PlatformBookings.Audit(
            command.Operator,
            CalendarOperatorAudit.PublicBookingReassigned,
            booking,
            new { hostUserId = command.ToHostUserId },
            command.Reason,
            new { hostUserId = previous }
        );
        if (audit.IsFailure)
            return Result.Failure<PublicBookingAdminItem>(audit.Error);
        var reason = command.Reason!.Trim();
        var token = await scheduler.ReassignAsync(
            page,
            booking,
            appointment.Value,
            command.ToHostUserId,
            command.UserId,
            reason,
            now,
            ct
        );
        if (token.IsFailure)
            return Result.Failure<PublicBookingAdminItem>(token.Error);

        await unitOfWork.SaveChangesAsync(ct);
        await bus.PublishAsync(
            await notices.RescheduledAsync(
                page,
                booking,
                booking.SlotStartUtc,
                PublicBookingActor.Staff,
                reason,
                token.Value,
                ct,
                previousHostUserId: previous
            )
        );
        await CalendarOperatorAudit.PublishAsync(bus, audit.Value);
        return Result.Success(PlatformViews.Booking(page, booking));
    }
}

/// <summary>Anota si la demo se hizo o el visitante no llegó (solo después de terminada).</summary>
public static class MarkPublicBookingOutcomeHandler
{
    public static async Task<Result<PublicBookingAdminItem>> Handle(
        MarkPublicBookingOutcomeCommand command,
        IPublicBookingRepository bookings,
        IBookingPageRepository pages,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var booking = await bookings.GetByIdAsync(command.TenantId, command.BookingId, ct);
        var page = booking is null ? null : await pages.GetByIdAsync(booking.TenantId, booking.BookingPageId, ct);
        if (booking is null || page is null)
            return Result.Failure<PublicBookingAdminItem>(PublicBookingErrors.NotFound);

        var audit = PlatformBookings.Audit(
            command.Operator,
            CalendarOperatorAudit.PublicBookingOutcomeMarked,
            booking,
            new { outcome = command.Outcome.ToString() }
        );
        if (audit.IsFailure)
            return Result.Failure<PublicBookingAdminItem>(audit.Error);
        var marked = booking.MarkOutcome(command.Outcome, command.UserId, DateTime.UtcNow);
        if (marked.IsFailure)
            return Result.Failure<PublicBookingAdminItem>(marked.Error);

        await unitOfWork.SaveChangesAsync(ct);
        await CalendarOperatorAudit.PublishAsync(bus, audit.Value);
        return Result.Success(PlatformViews.Booking(page, booking));
    }
}

/// <summary>Las reservas de una página por horario de la demo, filtradas y paginadas.</summary>
public static class ListPublicBookingsHandler
{
    public const int MaxRangeDays = 366;
    public const int MaxPageSize = 200;

    public static async Task<Result<PublicBookingListResponse>> Handle(
        ListPublicBookingsQuery query,
        IPublicBookingRepository bookings,
        IBookingPageRepository pages,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        if (!IsValidRange(query.FromUtc, query.ToUtc) || query.Page < 1 || query.PageSize is < 1 or > MaxPageSize)
            return Result.Failure<PublicBookingListResponse>(PublicBookingErrors.RangeInvalid);
        var page = await pages.GetByIdAsync(query.TenantId, query.PageId, ct);
        if (page is null)
            return Result.Failure<PublicBookingListResponse>(BookingPageErrors.NotFound);

        var filter = new PublicBookingFilter(
            query.TenantId,
            query.PageId,
            query.FromUtc,
            query.ToUtc,
            query.Status,
            string.IsNullOrWhiteSpace(query.HeardAbout) ? null : query.HeardAbout.Trim(),
            query.Source,
            query.HostUserId
        );
        var (items, total) = await bookings.ListAsync(filter, query.Page, query.PageSize, ct);
        var views = new List<PublicBookingAdminItem>(items.Count);
        foreach (var booking in items)
            views.Add(PlatformViews.Booking(page, booking));

        // V2-F2-L09: los datos del prospecto son una lectura sensible; se registran filtros y conteos, nunca filas.
        var audit = CalendarOperatorAudit.Build(
            query.Operator,
            CalendarOperatorAudit.PublicBookingsViewed,
            CalendarOperatorAudit.BookingPageResource,
            query.PageId.ToString(),
            after: new
            {
                fromUtc = query.FromUtc,
                toUtc = query.ToUtc,
                status = query.Status?.ToString(),
                source = query.Source?.ToString(),
                hostUserId = query.HostUserId,
                page = query.Page,
                pageSize = query.PageSize,
                rows = views.Count,
                total,
            },
            sensitiveRead: true
        );
        if (audit.IsFailure)
            return Result.Failure<PublicBookingListResponse>(audit.Error);
        if (audit.Value is not null)
        {
            await unitOfWork.SaveChangesAsync(ct);
            await bus.PublishAsync(audit.Value);
        }
        return Result.Success(new PublicBookingListResponse(views, total, query.Page, query.PageSize));
    }

    internal static bool IsValidRange(DateTime fromUtc, DateTime toUtc) =>
        toUtc > fromUtc && toUtc - fromUtc <= TimeSpan.FromDays(MaxRangeDays);
}

/// <summary>
/// V2-F7-L07: «Mis demos». El anfitrión ve las suyas sin correo ni teléfono del prospecto; el usuario
/// sale del token y no se puede pedir el de otro. Lectura sensible: se registran filtros y conteos, nunca filas.
/// </summary>
public static class ListMyDemosHandler
{
    public static async Task<Result<PublicBookingListResponse>> Handle(
        ListMyDemosQuery query,
        IPublicBookingRepository bookings,
        IBookingPageRepository pages,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        if (
            !ListPublicBookingsHandler.IsValidRange(query.FromUtc, query.ToUtc)
            || query.Page < 1
            || query.PageSize is < 1 or > ListPublicBookingsHandler.MaxPageSize
        )
            return Result.Failure<PublicBookingListResponse>(PublicBookingErrors.RangeInvalid);

        var (items, total) = await bookings.ListAsync(
            new PublicBookingFilter(
                query.TenantId,
                null,
                query.FromUtc,
                query.ToUtc,
                query.Status,
                HostUserId: query.UserId
            ),
            query.Page,
            query.PageSize,
            ct
        );
        var byId = (await pages.ListAsync(query.TenantId, ct)).ToDictionary(p => p.Id);
        var views = new List<PublicBookingAdminItem>(items.Count);
        foreach (var booking in items)
            if (byId.TryGetValue(booking.BookingPageId, out var page))
                views.Add(HostView(page, booking));

        var audit = CalendarOperatorAudit.Build(
            query.Operator,
            CalendarOperatorAudit.MyDemosViewed,
            // El recurso es el conjunto de demos del anfitrión: su id, no el de una reserva.
            CalendarOperatorAudit.PublicBookingResource,
            query.UserId.ToString(),
            after: new
            {
                fromUtc = query.FromUtc,
                toUtc = query.ToUtc,
                status = query.Status?.ToString(),
                page = query.Page,
                pageSize = query.PageSize,
                rows = views.Count,
                total,
            },
            sensitiveRead: true
        );
        if (audit.IsFailure)
            return Result.Failure<PublicBookingListResponse>(audit.Error);
        if (audit.Value is not null)
        {
            await unitOfWork.SaveChangesAsync(ct);
            await bus.PublishAsync(audit.Value);
        }
        return Result.Success(new PublicBookingListResponse(views, total, query.Page, query.PageSize));
    }

    // Decisión del dueño (F10): el anfitrión ve nombre, empresa e interés y su enlace; el contacto queda en Bookings.
    private static PublicBookingAdminItem HostView(BookingPage page, PublicBooking booking) =>
        PlatformViews.Booking(page, booking) with
        {
            Email = null,
            Phone = null,
            MeetingUrl = page.Hosts.FirstOrDefault(host => host.UserId == booking.HostUserId)?.MeetingUrl,
        };
}

/// <summary>Cuántas demos del rango por estado, por "How did you hear about us?" y por origen.</summary>
public static class GetPublicBookingSummaryHandler
{
    public static async Task<Result<PublicBookingSummaryResponse>> Handle(
        GetPublicBookingSummaryQuery query,
        IPublicBookingRepository bookings,
        IBookingPageRepository pages,
        CancellationToken ct
    )
    {
        if (!ListPublicBookingsHandler.IsValidRange(query.FromUtc, query.ToUtc))
            return Result.Failure<PublicBookingSummaryResponse>(PublicBookingErrors.RangeInvalid);
        var page = await pages.GetByIdAsync(query.TenantId, query.PageId, ct);
        if (page is null)
            return Result.Failure<PublicBookingSummaryResponse>(BookingPageErrors.NotFound);

        var counts = await bookings.CountAsync(
            new PublicBookingFilter(query.TenantId, query.PageId, query.FromUtc, query.ToUtc),
            ct
        );
        var labels = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var option in page.HeardAboutOptions)
            labels[option.Code] = option.LabelEn;

        var total = 0;
        foreach (var count in counts.ByStatus.Values)
            total += count;
        return Result.Success(
            new PublicBookingSummaryResponse(
                total,
                Rows(counts.ByStatus, key => key.ToString(), _ => null),
                Rows(counts.ByHeardAbout, key => key, key => labels.GetValueOrDefault(key)),
                Rows(counts.BySource, key => key.ToString(), _ => null),
                Rows(counts.ByUtmSource, key => key.Length == 0 ? "(none)" : key, _ => null)
            )
        );
    }

    /// <summary>De mayor a menor; a igual cantidad, por clave (orden estable para el panel).</summary>
    private static List<PublicBookingCount> Rows<TKey>(
        IReadOnlyDictionary<TKey, int> source,
        Func<TKey, string> key,
        Func<string, string?> label
    )
        where TKey : notnull
    {
        var rows = new List<PublicBookingCount>(source.Count);
        foreach (var (rawKey, count) in source)
        {
            var name = key(rawKey);
            rows.Add(new PublicBookingCount(name, label(name), count));
        }
        rows.Sort((a, b) => a.Count != b.Count ? b.Count.CompareTo(a.Count) : string.CompareOrdinal(a.Key, b.Key));
        return rows;
    }
}

/// <summary>A quién se puede reasignar la demo ahora (los mismos que aceptaría la reasignación).</summary>
public static class ListRescheduleOptionsHandler
{
    public const int DaysAhead = 14;

    public static async Task<Result<IReadOnlyList<DateTime>>> Handle(
        ListRescheduleOptionsQuery query,
        IPublicBookingRepository bookings,
        IBookingPageRepository pages,
        PublicBookingScheduler scheduler,
        CancellationToken ct
    )
    {
        var booking = await bookings.GetByIdAsync(query.TenantId, query.BookingId, ct);
        var page = booking is null ? null : await pages.GetByIdAsync(booking.TenantId, booking.BookingPageId, ct);
        if (booking is null || page is null)
            return Result.Failure<IReadOnlyList<DateTime>>(PublicBookingErrors.NotFound);
        var type = await scheduler.TypeOfAsync(page, ct);
        if (type is null)
            return Result.Success<IReadOnlyList<DateTime>>([]);
        var now = DateTime.UtcNow;
        return Result.Success(await scheduler.ListStartsAsync(page, type, now, now.AddDays(DaysAhead), now, ct));
    }
}

public static class ListReassignCandidatesHandler
{
    public static async Task<Result<IReadOnlyList<ReassignCandidateView>>> Handle(
        ListReassignCandidatesQuery query,
        IPublicBookingRepository bookings,
        IBookingPageRepository pages,
        PublicBookingScheduler scheduler,
        CancellationToken ct
    )
    {
        var booking = await bookings.GetByIdAsync(query.TenantId, query.BookingId, ct);
        var page = booking is null ? null : await pages.GetByIdAsync(booking.TenantId, booking.BookingPageId, ct);
        if (booking is null || page is null)
            return Result.Failure<IReadOnlyList<ReassignCandidateView>>(PublicBookingErrors.NotFound);
        var hosts = await scheduler.ReassignCandidatesAsync(page, booking, DateTime.UtcNow, ct);
        return Result.Success<IReadOnlyList<ReassignCandidateView>>([
            .. hosts.Select(h => new ReassignCandidateView(h.UserId, h.DisplayName)),
        ]);
    }
}
