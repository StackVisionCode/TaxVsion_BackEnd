using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using TaxVision.Calendar.Application.Appointments.Abstractions;
using TaxVision.Calendar.Application.Availability;
using TaxVision.Calendar.Application.Availability.Abstractions;
using TaxVision.Calendar.Application.Availability.Commands;
using TaxVision.Calendar.Application.Availability.Queries;
using TaxVision.Calendar.Application.Platform;
using TaxVision.Calendar.Application.PublicBookings.Abstractions;
using TaxVision.Calendar.Domain.Appointments;
using TaxVision.Calendar.Domain.PublicBookings;
using TaxVision.Calendar.Domain.Scheduling;
using Wolverine;

namespace TaxVision.Calendar.Application.PublicBookings.Platform;

// V2-F7-L06: el horario de los anfitriones desde su página. Reutiliza la disponibilidad de siempre (reglas
// semanales por persona); la página solo comprueba que el usuario sea su anfitrión.

public sealed record GetBookingPageHostAvailabilityQuery(Guid TenantId, Guid PageId, Guid HostUserId);

public sealed record ChangeBookingPageHostAvailabilityCommand(
    Guid TenantId,
    Guid UserId,
    Guid PageId,
    Guid HostUserId,
    IReadOnlyList<AvailabilityRuleInput> Rules,
    string? Reason,
    PlatformOperatorStamp? Operator = null
);

public sealed record GetBookingPageHostScheduleQuery(Guid TenantId, Guid PageId, DateTime FromUtc, DateTime ToUtc);

/// <summary>Ocupado: una demo de esta página, otra cita o una ausencia. Sin título, asistentes ni visitante.</summary>
public sealed record HostBusyBlockView(DateTime StartUtc, DateTime EndUtc, string Kind);

public sealed record HostScheduleView(
    Guid UserId,
    string DisplayName,
    bool IsActive,
    bool IsPaused,
    IReadOnlyList<DateTime> FreeStarts,
    IReadOnlyList<HostBusyBlockView> Busy
);

public sealed record BookingPageHostScheduleView(
    DateTime FromUtc,
    DateTime ToUtc,
    int DurationMinutes,
    IReadOnlyList<HostScheduleView> Hosts
);

internal static class HostSchedulePages
{
    /// <summary>La página y que el usuario sea su anfitrión (atienda o esté pausado).</summary>
    public static async Task<Result<BookingPage>> HostPageAsync(
        IBookingPageRepository pages,
        Guid tenantId,
        Guid pageId,
        Guid hostUserId,
        CancellationToken ct
    )
    {
        var page = await pages.GetByIdAsync(tenantId, pageId, ct);
        if (page is null)
            return Result.Failure<BookingPage>(BookingPageErrors.NotFound);
        return page.Hosts.Any(h => h.UserId == hostUserId)
            ? Result.Success(page)
            : Result.Failure<BookingPage>(BookingPageErrors.HostNotOnPage);
    }
}

public static class GetBookingPageHostAvailabilityHandler
{
    public static async Task<Result<IReadOnlyList<AvailabilityRuleResponse>>> Handle(
        GetBookingPageHostAvailabilityQuery query,
        IBookingPageRepository pages,
        IAvailabilityRepository availability,
        CancellationToken ct
    )
    {
        var page = await HostSchedulePages.HostPageAsync(pages, query.TenantId, query.PageId, query.HostUserId, ct);
        if (page.IsFailure)
            return Result.Failure<IReadOnlyList<AvailabilityRuleResponse>>(page.Error);
        return await ListAvailabilityRulesHandler.Handle(
            new ListAvailabilityRulesQuery(query.TenantId, query.HostUserId),
            availability,
            ct
        );
    }
}

/// <summary>Reemplaza el horario semanal del anfitrión (todo o nada) con motivo y auditoría del operador.</summary>
public static class ChangeBookingPageHostAvailabilityHandler
{
    public static async Task<Result<IReadOnlyList<AvailabilityRuleResponse>>> Handle(
        ChangeBookingPageHostAvailabilityCommand command,
        IBookingPageRepository pages,
        IAvailabilityRepository availability,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var page = await HostSchedulePages.HostPageAsync(
            pages,
            command.TenantId,
            command.PageId,
            command.HostUserId,
            ct
        );
        if (page.IsFailure)
            return Result.Failure<IReadOnlyList<AvailabilityRuleResponse>>(page.Error);
        if (!BookingPage.IsValidReason(command.Reason))
            return Result.Failure<IReadOnlyList<AvailabilityRuleResponse>>(BookingPageErrors.ReasonInvalid);

        var before = await availability.ListRulesAsync(command.TenantId, command.HostUserId, ct);
        var audit = PlatformPages.Audit(
            command.Operator,
            CalendarOperatorAudit.BookingPageHostAvailabilityChanged,
            command.PageId,
            new
            {
                userId = command.HostUserId,
                rules = before
                    .Select(AvailabilityRuleResponse.From)
                    .Select(r => Rule(r.DaysMask, r.StartTime, r.EndTime, r.TimeZoneId)),
            },
            new
            {
                userId = command.HostUserId,
                rules = command.Rules.Select(r => Rule(r.DaysMask, r.StartTime, r.EndTime, r.TimeZoneId)),
            },
            command.Reason
        );
        if (audit.IsFailure)
            return Result.Failure<IReadOnlyList<AvailabilityRuleResponse>>(audit.Error);

        var replaced = await ReplaceAvailabilityRulesHandler.Handle(
            new ReplaceAvailabilityRulesCommand(
                command.TenantId,
                command.UserId,
                command.HostUserId,
                CanManageOthers: true,
                command.Rules
            ),
            availability,
            unitOfWork,
            ct
        );
        if (replaced.IsSuccess)
            await CalendarOperatorAudit.PublishAsync(bus, audit.Value);
        return replaced;
    }

    private static object Rule(int daysMask, TimeOnly start, TimeOnly end, string? timeZoneId) =>
        new
        {
            daysMask,
            start = start.ToString("HH:mm"),
            end = end.ToString("HH:mm"),
            timeZoneId,
        };
}

/// <summary>
/// El horario efectivo de cada anfitrión de la página en el rango: los comienzos que ofrece (los mismos que ve el
/// visitante) y lo ocupado, sin título, asistentes ni nada del visitante.
/// </summary>
public static class GetBookingPageHostScheduleHandler
{
    public const int MaxRangeDays = 31;
    public const string DemoKind = "Demo";
    public const string AppointmentKind = "Appointment";
    public const string BlockedKind = "Blocked";

    public static async Task<Result<BookingPageHostScheduleView>> Handle(
        GetBookingPageHostScheduleQuery query,
        IBookingPageRepository pages,
        IAppointmentRepository appointments,
        IAvailabilityRepository availability,
        PublicBookingScheduler scheduler,
        CancellationToken ct
    )
    {
        if (query.ToUtc <= query.FromUtc || (query.ToUtc - query.FromUtc).TotalDays > MaxRangeDays)
            return Result.Failure<BookingPageHostScheduleView>(PublicBookingErrors.RangeInvalid);
        var page = await pages.GetByIdAsync(query.TenantId, query.PageId, ct);
        if (page is null)
            return Result.Failure<BookingPageHostScheduleView>(BookingPageErrors.NotFound);

        var now = DateTime.UtcNow;
        var type = await scheduler.TypeOfAsync(page, ct);
        var hosts = new List<HostScheduleView>();
        foreach (var host in page.Hosts.OrderBy(h => h.SortOrder))
        {
            var free =
                host.IsActive && type is not null
                    ? await scheduler.HostFreeStartsAsync(page, type, host.UserId, query.FromUtc, query.ToUtc, now, ct)
                    : [];
            hosts.Add(
                new HostScheduleView(
                    host.UserId,
                    host.DisplayName,
                    host.IsActive,
                    host.IsPaused,
                    free,
                    await BusyAsync(page, host.UserId, query, appointments, availability, ct)
                )
            );
        }
        var duration = type is null ? 0 : (int)type.DefaultDuration.TotalMinutes;
        return Result.Success(new BookingPageHostScheduleView(query.FromUtc, query.ToUtc, duration, hosts));
    }

    private static async Task<List<HostBusyBlockView>> BusyAsync(
        BookingPage page,
        Guid hostUserId,
        GetBookingPageHostScheduleQuery query,
        IAppointmentRepository appointments,
        IAvailabilityRepository availability,
        CancellationToken ct
    )
    {
        var busy = new List<HostBusyBlockView>();
        foreach (
            var appointment in await appointments.ListForUserRangeAsync(
                query.TenantId,
                hostUserId,
                query.FromUtc,
                query.ToUtc,
                ct
            )
        )
        {
            if (appointment.Status == AppointmentStatus.Cancelled)
                continue;
            var expanded = OccurrenceExpander.Expand(appointment, query.FromUtc, query.ToUtc);
            if (expanded.IsFailure)
                continue;
            var kind = appointment.BookingPageId == page.Id ? DemoKind : AppointmentKind;
            foreach (var occurrence in expanded.Value)
                busy.Add(new HostBusyBlockView(occurrence.StartUtc, occurrence.EndUtc, kind));
        }
        foreach (
            var block in await availability.ListBlocksAsync(query.TenantId, hostUserId, query.FromUtc, query.ToUtc, ct)
        )
            busy.Add(new HostBusyBlockView(block.StartUtc, block.EndUtc, BlockedKind));
        busy.Sort((a, b) => a.StartUtc.CompareTo(b.StartUtc));
        return busy;
    }
}
