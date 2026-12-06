using System.Text.Json.Serialization;
using TaxVision.Calendar.Api.Controllers;
using TaxVision.Calendar.Domain.PublicBookings;

namespace TaxVision.Calendar.Api.Requests;

// Lo que manda el equipo de la plataforma (futuro admin panel o Postman). El tenant y el usuario salen del token.

public sealed record BookingPageRequest(
    string? Slug,
    string? TitleEn,
    string? TitleEs,
    string? DescriptionEn,
    string? DescriptionEs,
    Guid AppointmentTypeId
);

public sealed record BookingPageRulesRequest(
    int MinNoticeMinutes,
    int MaxDaysAhead,
    int BufferMinutes,
    int SlotStepMinutes,
    bool RequireEmailVerification,
    int? ReminderHoursBefore,
    IReadOnlyList<int>? IcsAlarmMinutes
);

public sealed record BookingPageFieldsRequest(
    BookingFieldMode PhoneField,
    BookingFieldMode OfficeSizeField,
    BookingFieldMode InterestField
);

public sealed record BookingPageConsentRequest(
    string? PrivacyNoticeEn,
    string? PrivacyNoticeEs,
    string? MarketingConsentEn,
    string? MarketingConsentEs,
    string? ConsentVersion
);

public sealed record BookingPageHostsRequest(IReadOnlyList<BookingPageHostInput>? Hosts);

/// <summary>V2-F7-L01: suma un anfitrión. <c>ExpectedVersion</c> es la <c>version</c> leída de la página.</summary>
public sealed record BookingPageHostAddRequest(
    Guid UserId,
    string? DisplayName,
    string? NotificationEmail,
    string? MeetingUrl,
    int SortOrder,
    string? TimeZoneId,
    string? Reason,
    [property: JsonRequired] long ExpectedVersion
);

public sealed record BookingPageHostUpdateRequest(
    string? DisplayName,
    string? NotificationEmail,
    string? MeetingUrl,
    int SortOrder,
    string? TimeZoneId,
    string? Reason,
    [property: JsonRequired] long ExpectedVersion
);

/// <summary>Quitar siempre traspasa: <c>UpcomingPolicy</c> solo admite <c>Handover</c>.</summary>
public sealed record BookingPageHostRemoveRequest(
    string? Reason,
    [property: JsonRequired] long ExpectedVersion,
    HostUpcomingPolicy UpcomingPolicy = HostUpcomingPolicy.Handover
);

/// <summary>V2-F7-L04: pausar con motivo, regreso opcional (UTC) y qué hacer con sus demos futuras.</summary>
public sealed record BookingPageHostPauseRequest(
    string? Reason,
    DateTime? ResumeAtUtc,
    [property: JsonRequired] long ExpectedVersion,
    HostUpcomingPolicy UpcomingPolicy = HostUpcomingPolicy.Handover
);

public sealed record BookingPageHostResumeRequest(string? Reason, [property: JsonRequired] long ExpectedVersion);

/// <summary>V2-F7-L06: el horario semanal completo del anfitrión (reemplaza al anterior), con motivo.</summary>
public sealed record BookingPageHostAvailabilityRequest(IReadOnlyList<AvailabilityRuleRequest>? Rules, string? Reason);

/// <summary>F10: tiempo libre del anfitrión, en UTC, con motivo.</summary>
public sealed record BookingPageHostTimeOffRequest(DateTime StartUtc, DateTime EndUtc, string? Reason);

/// <summary>F10: quitar un tiempo libre pide motivo.</summary>
public sealed record BookingPageHostTimeOffRemoveRequest(string? Reason);

/// <summary>V2-F7-L03: vista previa del traspaso; «Keep» solo tiene sentido al pausar.</summary>
public sealed record HostHandoverPreviewRequest(HostUpcomingPolicy UpcomingPolicy = HostUpcomingPolicy.Handover);

/// <summary>V2-F7-L02/L03: ventana de carga (días) y plazo para reprogramar (horas).</summary>
public sealed record BookingPageHandoverSettingsRequest(
    int LoadWindowDays,
    int RescheduleDeadlineHours,
    string? Reason,
    [property: JsonRequired] long ExpectedVersion
);

public sealed record BookingPageHeardAboutOptionsRequest(IReadOnlyList<HeardAboutOptionInput>? Options);

public sealed record StaffCancelPublicBookingRequest(string? Reason);

public sealed record StaffReschedulePublicBookingRequest(DateTime SlotStartUtc, string? Reason);

/// <summary>V2-F7-L05: a quién pasa la demo (misma hora) y por qué.</summary>
public sealed record ReassignPublicBookingRequest([property: JsonRequired] Guid ToHostUserId, string? Reason);

public sealed record PublicBookingOutcomeRequest(PublicBookingOutcome Outcome);
