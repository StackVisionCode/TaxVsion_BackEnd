using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Platform.OperatorAudit;
using BuildingBlocks.Results;
using Wolverine;

namespace TaxVision.Calendar.Application.Platform;

/// <summary>
/// V2-F2-L09: acciones de operador que Calendar registra en la auditoría de plataforma (páginas públicas y sus demos).
/// Solo con el sello del comando. Se arma antes de guardar y se publica después; nunca lleva datos del prospecto.
/// </summary>
public static class CalendarOperatorAudit
{
    public const string SourceService = "Calendar";
    public const string BookingPageResource = "BookingPage";
    public const string PublicBookingResource = "PublicBooking";

    public const string BookingPageCreated = "calendar.booking_page_created";
    public const string BookingPageUpdated = "calendar.booking_page_updated";
    public const string BookingPageRulesChanged = "calendar.booking_page_rules_changed";
    public const string BookingPageFieldsChanged = "calendar.booking_page_fields_changed";
    public const string BookingPageConsentChanged = "calendar.booking_page_consent_changed";
    public const string BookingPageHostsChanged = "calendar.booking_page_hosts_changed";
    public const string BookingPageHeardAboutOptionsChanged = "calendar.booking_page_heard_about_options_changed";
    public const string BookingPageActivated = "calendar.booking_page_activated";
    public const string BookingPageDeactivated = "calendar.booking_page_deactivated";
    public const string BookingPageHostAdded = "calendar.booking_page_host_added";
    public const string BookingPageHostUpdated = "calendar.booking_page_host_updated";
    public const string BookingPageHostRemoved = "calendar.booking_page_host_removed";
    public const string BookingPageHostPaused = "calendar.booking_page_host_paused";
    public const string BookingPageHostResumed = "calendar.booking_page_host_resumed";
    public const string BookingPageHostAvailabilityChanged = "calendar.booking_page_host_availability_changed";
    public const string BookingPageHostTimeOffAdded = "calendar.booking_page_host_time_off_added";
    public const string BookingPageHostTimeOffRemoved = "calendar.booking_page_host_time_off_removed";
    public const string BookingPageHandoverSettingsChanged = "calendar.booking_page_handover_settings_changed";
    public const string PublicBookingCancelled = "calendar.public_booking_cancelled";
    public const string PublicBookingRescheduled = "calendar.public_booking_rescheduled";
    public const string PublicBookingReassigned = "calendar.public_booking_reassigned";
    public const string PublicBookingOutcomeMarked = "calendar.public_booking_outcome_marked";
    public const string PublicBookingsViewed = "calendar.public_bookings_viewed";
    public const string MyDemosViewed = "calendar.my_demos_viewed";

    public static Result<PlatformOperatorActionRecordedIntegrationEvent?> Build(
        PlatformOperatorStamp? stamp,
        string action,
        string resourceType,
        string resourceId,
        object? before = null,
        object? after = null,
        string? reason = null,
        bool sensitiveRead = false
    ) =>
        PlatformOperatorAudit.BuildFor(
            stamp,
            SourceService,
            new PlatformOperatorAction(action, resourceType, resourceId)
            {
                Before = before,
                After = after,
                Reason = ReasonOf(reason),
                IsSensitiveRead = sensitiveRead,
            }
        );

    /// <summary>Solo viaja el motivo que cumple <see cref="PlatformReason"/>; el completo queda en la reserva.</summary>
    public static string? ReasonOf(string? reason) =>
        PlatformReason.Create(reason) is { IsSuccess: true } parsed ? parsed.Value.Value : null;

    public static async Task PublishAsync(IMessageBus bus, PlatformOperatorActionRecordedIntegrationEvent? record)
    {
        if (record is not null)
            await bus.PublishAsync(record);
    }
}
