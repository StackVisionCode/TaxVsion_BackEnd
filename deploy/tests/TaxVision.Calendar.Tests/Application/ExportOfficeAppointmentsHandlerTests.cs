using System.Reflection;
using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.RateLimiting;
using Microsoft.Extensions.Logging;
using TaxVision.Calendar.Api.Controllers;
using TaxVision.Calendar.Application.Appointments.Exports;
using TaxVision.Calendar.Domain.Appointments;
using TaxVision.Calendar.Domain.ValueObjects;
using Xunit;

namespace TaxVision.Calendar.Tests.Application;

/// <summary>CP-08 (D-45): exportación de las citas de la oficina, con invitados y cambios de series.</summary>
public sealed class ExportOfficeAppointmentsHandlerTests
{
    private static readonly Guid TenantId = Guid.NewGuid();
    private static readonly Guid AdminId = Guid.NewGuid();
    private static readonly Guid TypeId = Guid.NewGuid();
    private static readonly DateTime Start = new(2026, 12, 15, 14, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task Exports_appointments_and_attendees_with_names()
    {
        var appointment = Appointment
            .Schedule(
                TenantId,
                AppointmentTitle.Create("@Review 2025 return").Value,
                EventTiming.PointInTimeOf(Start, Start.AddMinutes(30), "America/New_York").Value,
                TypeId,
                AdminId,
                DateTime.UtcNow,
                attendees:
                [
                    new InitialAttendee(
                        AttendeeKind.External,
                        null,
                        null,
                        AttendeeSnapshot.Create("Jane Doe", "jane@acme-tax.com").Value,
                        IsRequired: true,
                        Accepted: true
                    ),
                ]
            )
            .Value;
        var logger = new CapturingLogger();

        var result = await ExportOfficeAppointmentsHandler.Handle(
            new ExportOfficeAppointmentsQuery(TenantId, AdminId, "corr-1"),
            new FakeReader([appointment]),
            logger,
            CancellationToken.None
        );

        Assert.True(result.IsSuccess);
        var export = result.Value;
        Assert.Equal(
            ["appointments.csv", "appointment-attendees.csv", "appointment-series-changes.csv"],
            export.Tables.Select(table => table.EntryName)
        );
        var row = Assert.Single(export.Tables[0].Rows);
        Assert.Contains("'@Review 2025 return", row);
        Assert.Contains("Tax review", row);
        Assert.Contains("2026-12-15T14:00:00Z", row);
        Assert.Contains("America/New_York", row);
        var attendee = Assert.Single(export.Tables[1].Rows);
        Assert.Contains("jane@acme-tax.com", attendee);
        Assert.Contains("granted, 1 rows", Assert.Single(logger.Messages));
    }

    [Fact]
    public async Task Refuses_an_office_above_the_cap_and_audits_it()
    {
        var logger = new CapturingLogger();

        var result = await ExportOfficeAppointmentsHandler.Handle(
            new ExportOfficeAppointmentsQuery(TenantId, AdminId, "corr-1"),
            new FakeReader([], ExportOfficeAppointmentsHandler.MaxAppointments + 1),
            logger,
            CancellationToken.None
        );

        Assert.Equal("Export.TooLarge", result.Error.Code);
        Assert.Contains("denied.too_large", Assert.Single(logger.Messages));
    }

    [Fact]
    public void Only_the_tenant_admin_exports_and_the_route_is_for_closed_offices()
    {
        var action = typeof(CalendarExportsController).GetMethod(nameof(CalendarExportsController.Appointments))!;

        Assert.NotNull(action.GetCustomAttribute<ClosedTenantExportRouteAttribute>());
        Assert.Equal("calendar.i.office_export", action.GetCustomAttribute<RateLimitAttribute>()?.PolicyName);
        Assert.NotNull(typeof(CalendarExportsController).GetCustomAttribute<DenyPlatformAdminAttribute>());
        Assert.Equal(
            [ActorType.TenantAdmin],
            typeof(CalendarExportsController).GetCustomAttribute<AllowActorTypesAttribute>()!.ActorTypes
        );
    }

    private sealed class FakeReader(IReadOnlyList<Appointment> appointments, int? count = null)
        : IAppointmentOfficeExportReader
    {
        public Task<int> CountAsync(Guid tenantId, CancellationToken ct = default) =>
            Task.FromResult(count ?? appointments.Count);

        public Task<IReadOnlyList<Appointment>> ReadPageAsync(
            Guid tenantId,
            int pageIndex,
            int pageSize,
            CancellationToken ct = default
        ) => Task.FromResult<IReadOnlyList<Appointment>>([.. appointments.Skip(pageIndex * pageSize).Take(pageSize)]);

        public Task<IReadOnlyDictionary<Guid, string>> TypeNamesAsync(Guid tenantId, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyDictionary<Guid, string>>(
                new Dictionary<Guid, string> { [TypeId] = "Tax review" }
            );

        public Task<IReadOnlyDictionary<Guid, string>> CustomerNamesAsync(
            Guid tenantId,
            CancellationToken ct = default
        ) => Task.FromResult<IReadOnlyDictionary<Guid, string>>(new Dictionary<Guid, string>());
    }

    private sealed class CapturingLogger : ILogger<ExportOfficeAppointmentsQuery>
    {
        public List<string> Messages { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter
        ) => Messages.Add(formatter(state, exception));
    }
}
