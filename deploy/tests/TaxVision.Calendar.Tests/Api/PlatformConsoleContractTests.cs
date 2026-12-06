using TaxVision.Calendar.Api.Controllers;
using TaxVision.Calendar.Application.Availability;
using TaxVision.Calendar.Application.PublicBookings;
using TaxVision.Calendar.Application.PublicBookings.Platform;
using TaxVision.Testing.PlatformAuthorization;

namespace TaxVision.Calendar.Tests.Api;

/// <summary>Contrato con la consola de plataforma: los endpoints de Calendar que usa existen y traen lo que lee.</summary>
public sealed class PlatformConsoleContractTests
{
    private const string Pages = "/calendar/platform/booking-pages";
    private const string Bookings = "/calendar/platform/bookings";

    [PlatformConsoleContractFact]
    public void Console_contract_matches_the_calendar_endpoints()
    {
        // PlatformBookingPagesController responde IActionResult con Run<T>: el T de cada acción.
        var options = new PlatformConsoleContractOptions();
        var responses = options.Responses;
        responses[$"GET {Pages}"] = typeof(IReadOnlyList<BookingPageSummary>);
        responses[$"GET {Pages}/directory"] = typeof(IReadOnlyList<BookingPageDirectoryItem>);
        responses[$"GET {Pages}/{{pageId}}"] = typeof(BookingPageAdminView);
        responses[$"GET {Pages}/{{pageId}}/bookings"] = typeof(PublicBookingListResponse);
        responses[$"GET {Pages}/{{pageId}}/handover-settings"] = typeof(BookingPageHandoverSettingsView);
        responses[$"PUT {Pages}/{{pageId}}/handover-settings"] = typeof(BookingPageHandoverSettingsView);
        responses[$"POST {Pages}/{{pageId}}/hosts"] = typeof(BookingPageAdminView);
        responses[$"GET {Pages}/{{pageId}}/hosts/schedule"] = typeof(BookingPageHostScheduleView);
        responses[$"PUT {Pages}/{{pageId}}/hosts/{{userId}}"] = typeof(BookingPageAdminView);
        responses[$"GET {Pages}/{{pageId}}/hosts/{{userId}}/availability"] =
            typeof(IReadOnlyList<AvailabilityRuleResponse>);
        responses[$"PUT {Pages}/{{pageId}}/hosts/{{userId}}/availability"] =
            typeof(IReadOnlyList<AvailabilityRuleResponse>);
        responses[$"GET {Pages}/{{pageId}}/hosts/{{userId}}/time-off"] = typeof(IReadOnlyList<HostTimeOffView>);
        responses[$"POST {Pages}/{{pageId}}/hosts/{{userId}}/time-off"] = typeof(HostTimeOffView);
        responses[$"POST {Pages}/{{pageId}}/hosts/{{userId}}/handover/preview"] = typeof(HostHandoverPreview);
        responses[$"POST {Pages}/{{pageId}}/hosts/{{userId}}/pause"] = typeof(BookingPageHostHandoverResponse);
        responses[$"POST {Pages}/{{pageId}}/hosts/{{userId}}/remove"] = typeof(BookingPageHostHandoverResponse);
        responses[$"POST {Pages}/{{pageId}}/hosts/{{userId}}/resume"] = typeof(BookingPageAdminView);
        responses[$"POST {Bookings}/{{bookingId}}/cancel"] = typeof(PublicBookingAdminItem);
        responses[$"POST {Bookings}/{{bookingId}}/outcome"] = typeof(PublicBookingAdminItem);
        responses[$"POST {Bookings}/{{bookingId}}/reassign"] = typeof(PublicBookingAdminItem);
        responses[$"POST {Bookings}/{{bookingId}}/reschedule"] = typeof(PublicBookingAdminItem);
        // F10 (P-OPS-13): el detalle de la página guarda por bloque y recibe la página completa.
        responses[$"POST {Pages}"] = typeof(BookingPageAdminView);
        responses[$"PUT {Pages}/{{pageId}}"] = typeof(BookingPageAdminView);
        responses[$"PUT {Pages}/{{pageId}}/rules"] = typeof(BookingPageAdminView);
        responses[$"PUT {Pages}/{{pageId}}/fields"] = typeof(BookingPageAdminView);
        responses[$"PUT {Pages}/{{pageId}}/consent"] = typeof(BookingPageAdminView);
        responses[$"PUT {Pages}/{{pageId}}/heard-about-options"] = typeof(BookingPageAdminView);
        responses[$"POST {Pages}/{{pageId}}/activate"] = typeof(BookingPageAdminView);
        responses[$"POST {Pages}/{{pageId}}/deactivate"] = typeof(BookingPageAdminView);
        responses[$"GET {Pages}/{{pageId}}/bookings/summary"] = typeof(PublicBookingSummaryResponse);
        responses[$"GET {Bookings}/{{bookingId}}/reschedule-options"] = typeof(IReadOnlyList<DateTime>);
        responses[$"GET {Bookings}/{{bookingId}}/reassign-candidates"] = typeof(IReadOnlyList<ReassignCandidateView>);
        responses["GET /calendar/platform/my-demos"] = typeof(PublicBookingListResponse);

        PlatformConsoleContract.Verify("Calendar", typeof(AppointmentTypesController).Assembly, options);
    }
}
