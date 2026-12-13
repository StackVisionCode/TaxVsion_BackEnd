using System.Globalization;
using BuildingBlocks.Common;
using BuildingBlocks.Results;
using Microsoft.Extensions.Logging;
using TaxVision.Calendar.Domain.Appointments;
using static BuildingBlocks.Common.OfficeExportCells;

namespace TaxVision.Calendar.Application.Appointments.Exports;

/// <summary>
/// CP-08 (D-45): todas las citas de la oficina del token, con invitados y cambios de series, para el TenantAdmin
/// (también con la oficina cerrada o bloqueada). Sin tokens de RSVP ni enlaces de reunión.
/// </summary>
public sealed record ExportOfficeAppointmentsQuery(Guid TenantId, Guid RequestedByUserId, string CorrelationId);

/// <summary>Lectura de las citas de una oficina, sin filtro de asignación.</summary>
public interface IAppointmentOfficeExportReader
{
    Task<int> CountAsync(Guid tenantId, CancellationToken ct = default);

    /// <summary>Página de citas con invitados y excepciones, en orden de creación.</summary>
    Task<IReadOnlyList<Appointment>> ReadPageAsync(
        Guid tenantId,
        int pageIndex,
        int pageSize,
        CancellationToken ct = default
    );

    Task<IReadOnlyDictionary<Guid, string>> TypeNamesAsync(Guid tenantId, CancellationToken ct = default);

    Task<IReadOnlyDictionary<Guid, string>> CustomerNamesAsync(Guid tenantId, CancellationToken ct = default);
}

public static class OfficeAppointmentsExportErrors
{
    public static readonly Error TooLarge = new(
        "Export.TooLarge",
        "The office has more appointments than one export can hold. Contact support to get the full export."
    );
}

public static class ExportOfficeAppointmentsHandler
{
    public const int MaxAppointments = 200_000;
    public const int PageSize = 500;

    public static readonly IReadOnlyList<string> AppointmentHeaders =
    [
        "Appointment ID",
        "Title",
        "Status",
        "Type",
        "Timing",
        "Time zone",
        "Start (UTC)",
        "End (UTC)",
        "Start date",
        "End date",
        "Series start date",
        "Local start time",
        "Duration (minutes)",
        "Recurrence rule",
        "Location",
        "Virtual",
        "Customer ID",
        "Customer",
        "Tax year",
        "Organizer user ID",
        "Description",
        "Created at (UTC)",
        "Cancelled at (UTC)",
        "Cancellation reason",
    ];

    public static readonly IReadOnlyList<string> AttendeeHeaders =
    [
        "Appointment ID",
        "Kind",
        "Name",
        "Email",
        "User ID",
        "Customer ID",
        "Required",
        "Response",
        "Responded at (UTC)",
    ];

    public static readonly IReadOnlyList<string> ExceptionHeaders =
    [
        "Appointment ID",
        "Original start (UTC)",
        "Change",
        "New start (UTC)",
        "New end (UTC)",
        "New title",
        "New location",
        "Changed at (UTC)",
    ];

    public static async Task<Result<OfficeDataExport>> Handle(
        ExportOfficeAppointmentsQuery query,
        IAppointmentOfficeExportReader reader,
        ILogger<ExportOfficeAppointmentsQuery> logger,
        CancellationToken ct
    )
    {
        var total = await reader.CountAsync(query.TenantId, ct);
        if (total > MaxAppointments)
        {
            Audit(logger, query, "denied.too_large", total);
            return Result.Failure<OfficeDataExport>(OfficeAppointmentsExportErrors.TooLarge);
        }

        var types = await reader.TypeNamesAsync(query.TenantId, ct);
        var customers = await reader.CustomerNamesAsync(query.TenantId, ct);
        var appointments = new List<IReadOnlyList<string?>>(total);
        var attendees = new List<IReadOnlyList<string?>>();
        var exceptions = new List<IReadOnlyList<string?>>();
        for (var pageIndex = 0; ; pageIndex++)
        {
            var page = await reader.ReadPageAsync(query.TenantId, pageIndex, PageSize, ct);
            foreach (var appointment in page)
            {
                appointments.Add(AppointmentRow(appointment, types, customers));
                attendees.AddRange(appointment.Attendees.Select(attendee => AttendeeRow(appointment, attendee)));
                exceptions.AddRange(
                    appointment
                        .Exceptions.OrderBy(exception => exception.OriginalStartUtc)
                        .Select(exception => ExceptionRow(appointment, exception))
                );
            }
            if (appointments.Count > MaxAppointments)
            {
                Audit(logger, query, "denied.too_large", appointments.Count);
                return Result.Failure<OfficeDataExport>(OfficeAppointmentsExportErrors.TooLarge);
            }
            if (page.Count < PageSize)
                break;
        }

        Audit(logger, query, "granted", appointments.Count);
        return Result.Success(
            new OfficeDataExport(
                "appointments",
                [
                    new OfficeExportTable("appointments.csv", AppointmentHeaders, appointments),
                    new OfficeExportTable("appointment-attendees.csv", AttendeeHeaders, attendees),
                    new OfficeExportTable("appointment-series-changes.csv", ExceptionHeaders, exceptions),
                ]
            )
        );
    }

    private static IReadOnlyList<string?> AppointmentRow(
        Appointment appointment,
        IReadOnlyDictionary<Guid, string> types,
        IReadOnlyDictionary<Guid, string> customers
    )
    {
        var timing = appointment.Timing;
        return
        [
            appointment.Id.ToString(),
            Text(appointment.Title.Value),
            appointment.Status.ToString(),
            Text(types.GetValueOrDefault(appointment.AppointmentTypeId)),
            timing.Kind.ToString(),
            timing.TimeZone.Id,
            Utc(timing.StartUtc),
            Utc(timing.EndUtc),
            Day(timing.StartDate),
            Day(timing.EndDate),
            Day(timing.SeriesStartDate),
            timing.LocalStartTime?.ToString("HH:mm", CultureInfo.InvariantCulture),
            timing.Duration is { } duration ? Number((long)duration.TotalMinutes) : null,
            appointment.Recurrence?.Value,
            Text(appointment.Location?.Value),
            Flag(appointment.IsVirtual),
            Id(appointment.CustomerId),
            Text(appointment.CustomerId is { } customerId ? customers.GetValueOrDefault(customerId) : null),
            appointment.TaxYear is { } year ? Number(year) : null,
            Id(appointment.OrganizerUserId),
            Text(appointment.Description),
            Utc(appointment.CreatedAtUtc),
            Utc(appointment.CancelledAtUtc),
            Text(appointment.CancellationReason),
        ];
    }

    private static IReadOnlyList<string?> AttendeeRow(Appointment appointment, AppointmentAttendee attendee) =>
        [
            appointment.Id.ToString(),
            attendee.Kind.ToString(),
            Text(attendee.Snapshot.DisplayName),
            Text(attendee.Snapshot.Email),
            Id(attendee.UserId),
            Id(attendee.CustomerId),
            Flag(attendee.IsRequired),
            attendee.Response.ToString(),
            Utc(attendee.RespondedAtUtc),
        ];

    private static IReadOnlyList<string?> ExceptionRow(Appointment appointment, AppointmentException exception) =>
        [
            appointment.Id.ToString(),
            Utc(exception.OriginalStartUtc),
            exception.Kind.ToString(),
            Utc(exception.NewStartUtc),
            Utc(exception.NewEndUtc),
            Text(exception.NewTitle),
            Text(exception.NewLocation),
            Utc(exception.ModifiedAtUtc),
        ];

    // Auditoría de la descarga: quién, de qué oficina, resultado y cuántas citas; nunca el contenido.
    private static void Audit(ILogger logger, ExportOfficeAppointmentsQuery query, string outcome, int rows) =>
        logger.LogInformation(
            "Office export {Export} by user {UserId} of tenant {TenantId}: {Outcome}, {Rows} rows (correlation {CorrelationId}).",
            "calendar.appointments",
            query.RequestedByUserId,
            query.TenantId,
            outcome,
            rows,
            query.CorrelationId
        );
}
