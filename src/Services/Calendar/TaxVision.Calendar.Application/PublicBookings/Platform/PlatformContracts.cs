using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using TaxVision.Calendar.Domain.PublicBookings;

namespace TaxVision.Calendar.Application.PublicBookings.Platform;

// Lo que hace el equipo de la plataforma. El tenant y el usuario salen del token, nunca del cuerpo.

public sealed record CreateBookingPageCommand(
    Guid TenantId,
    Guid UserId,
    string? Slug,
    string? TitleEn,
    string? TitleEs,
    string? DescriptionEn,
    string? DescriptionEs,
    Guid AppointmentTypeId,
    PlatformOperatorStamp? Operator = null
);

public sealed record UpdateBookingPageCommand(
    Guid TenantId,
    Guid UserId,
    Guid PageId,
    string? Slug,
    string? TitleEn,
    string? TitleEs,
    string? DescriptionEn,
    string? DescriptionEs,
    Guid AppointmentTypeId,
    PlatformOperatorStamp? Operator = null
);

public sealed record ChangeBookingPageRulesCommand(
    Guid TenantId,
    Guid UserId,
    Guid PageId,
    int MinNoticeMinutes,
    int MaxDaysAhead,
    int BufferMinutes,
    int SlotStepMinutes,
    bool RequireEmailVerification,
    int? ReminderHoursBefore,
    IReadOnlyList<int> IcsAlarmMinutes,
    PlatformOperatorStamp? Operator = null
);

public sealed record ConfigureBookingPageFieldsCommand(
    Guid TenantId,
    Guid UserId,
    Guid PageId,
    BookingFieldMode PhoneField,
    BookingFieldMode OfficeSizeField,
    BookingFieldMode InterestField,
    PlatformOperatorStamp? Operator = null
);

public sealed record ChangeBookingPageConsentCommand(
    Guid TenantId,
    Guid UserId,
    Guid PageId,
    string? PrivacyNoticeEn,
    string? PrivacyNoticeEs,
    string? MarketingConsentEn,
    string? MarketingConsentEs,
    string? ConsentVersion,
    PlatformOperatorStamp? Operator = null
);

public sealed record SetBookingPageHostsCommand(
    Guid TenantId,
    Guid UserId,
    Guid PageId,
    IReadOnlyList<BookingPageHostInput> Hosts,
    PlatformOperatorStamp? Operator = null
);

public sealed record VerifyPlatformHostsQuery(Guid TenantId, IReadOnlyList<Guid> UserIds);

/// <summary>V2-F7-L01: suma un anfitrión ya verificado en Auth. <paramref name="ExpectedVersion"/> es la versión leída.</summary>
public sealed record AddBookingPageHostCommand(
    Guid TenantId,
    Guid UserId,
    Guid PageId,
    BookingPageHostInput Host,
    string? Reason,
    long ExpectedVersion,
    PlatformOperatorStamp? Operator = null
);

/// <summary>Cambia los datos de un anfitrión (no si atiende).</summary>
public sealed record UpdateBookingPageHostCommand(
    Guid TenantId,
    Guid UserId,
    Guid PageId,
    BookingPageHostInput Host,
    string? Reason,
    long ExpectedVersion,
    PlatformOperatorStamp? Operator = null
);

/// <summary>Quita un anfitrión de la página y traspasa sus demos futuras de esa página.</summary>
public sealed record RemoveBookingPageHostCommand(
    Guid TenantId,
    Guid UserId,
    Guid PageId,
    Guid HostUserId,
    string? Reason,
    HostUpcomingPolicy UpcomingPolicy,
    long ExpectedVersion,
    PlatformOperatorStamp? Operator = null
);

/// <summary>V2-F7-L04: pausa con motivo, fecha de regreso opcional y qué hacer con sus demos futuras.</summary>
public sealed record PauseBookingPageHostCommand(
    Guid TenantId,
    Guid UserId,
    Guid PageId,
    Guid HostUserId,
    string? Reason,
    DateTime? ResumeAtUtc,
    HostUpcomingPolicy UpcomingPolicy,
    long ExpectedVersion,
    PlatformOperatorStamp? Operator = null
);

public sealed record ResumeBookingPageHostCommand(
    Guid TenantId,
    Guid UserId,
    Guid PageId,
    Guid HostUserId,
    string? Reason,
    long ExpectedVersion,
    PlatformOperatorStamp? Operator = null
);

/// <summary>V2-F7-L02/L03: la ventana de carga y el plazo para reprogramar, guardados en la página.</summary>
public sealed record GetBookingPageHandoverSettingsQuery(Guid TenantId, Guid PageId);

public sealed record ChangeBookingPageHandoverSettingsCommand(
    Guid TenantId,
    Guid UserId,
    Guid PageId,
    int LoadWindowDays,
    int RescheduleDeadlineHours,
    string? Reason,
    long ExpectedVersion,
    PlatformOperatorStamp? Operator = null
);

public sealed record BookingPageHandoverSettingsView(int LoadWindowDays, int RescheduleDeadlineHours, long Version);

public sealed record SetBookingPageHeardAboutOptionsCommand(
    Guid TenantId,
    Guid UserId,
    Guid PageId,
    IReadOnlyList<HeardAboutOptionInput> Options,
    PlatformOperatorStamp? Operator = null
);

public sealed record ActivateBookingPageCommand(
    Guid TenantId,
    Guid UserId,
    Guid PageId,
    PlatformOperatorStamp? Operator = null
);

public sealed record DeactivateBookingPageCommand(
    Guid TenantId,
    Guid UserId,
    Guid PageId,
    PlatformOperatorStamp? Operator = null
);

public sealed record ListBookingPagesQuery(Guid TenantId);

/// <summary>Para elegir página y anfitrión sin leer la configuración (lectura de reservas).</summary>
public sealed record ListBookingPageDirectoryQuery(Guid TenantId);

public sealed record BookingPageDirectoryHost(Guid UserId, string DisplayName);

/// <summary>Solo id, título, si está activa y los anfitriones por nombre: sin correos, enlaces ni visitantes.</summary>
public sealed record BookingPageDirectoryItem(
    Guid Id,
    string Title,
    bool IsActive,
    IReadOnlyList<BookingPageDirectoryHost> Hosts
);

public sealed record ListReassignCandidatesQuery(Guid TenantId, Guid BookingId);

/// <summary>F10: horas libres de la página (las del visitante) para mover una demo, los próximos 14 días.</summary>
public sealed record ListRescheduleOptionsQuery(Guid TenantId, Guid BookingId);

public sealed record ReassignCandidateView(Guid UserId, string DisplayName);

public sealed record GetBookingPageQuery(Guid TenantId, Guid PageId);

public sealed record ListPublicBookingsQuery(
    Guid TenantId,
    Guid PageId,
    DateTime FromUtc,
    DateTime ToUtc,
    PublicBookingStatus? Status,
    string? HeardAbout,
    BookingEntrySource? Source,
    int Page = 1,
    int PageSize = 50,
    PlatformOperatorStamp? Operator = null,
    Guid? HostUserId = null
);

/// <summary>V2-F7-L07: las demos del usuario del token, de todas las páginas.</summary>
public sealed record ListMyDemosQuery(
    Guid TenantId,
    Guid UserId,
    DateTime FromUtc,
    DateTime ToUtc,
    PublicBookingStatus? Status = null,
    int Page = 1,
    int PageSize = 50,
    PlatformOperatorStamp? Operator = null
);

public sealed record GetPublicBookingSummaryQuery(Guid TenantId, Guid PageId, DateTime FromUtc, DateTime ToUtc);

public sealed record StaffCancelPublicBookingCommand(
    Guid TenantId,
    Guid UserId,
    Guid BookingId,
    string? Reason,
    PlatformOperatorStamp? Operator = null
);

/// <summary>V2-F7-L05: la demo pasa a otro anfitrión libre a la misma hora, con motivo.</summary>
public sealed record ReassignPublicBookingCommand(
    Guid TenantId,
    Guid UserId,
    Guid BookingId,
    Guid ToHostUserId,
    string? Reason,
    PlatformOperatorStamp? Operator = null
);

public sealed record StaffReschedulePublicBookingCommand(
    Guid TenantId,
    Guid UserId,
    Guid BookingId,
    DateTime SlotStartUtc,
    string? Reason,
    PlatformOperatorStamp? Operator = null
);

public sealed record MarkPublicBookingOutcomeCommand(
    Guid TenantId,
    Guid UserId,
    Guid BookingId,
    PublicBookingOutcome Outcome,
    PlatformOperatorStamp? Operator = null
);

// ---------- Respuestas ----------

public sealed record BookingPageHostView(
    Guid UserId,
    string DisplayName,
    string NotificationEmail,
    string MeetingUrl,
    int SortOrder,
    bool IsActive,
    string? TimeZoneId,
    // V2-F7-L04: pausado (no atiende, sigue en la página), con su motivo y la fecha de regreso si la tiene.
    bool IsPaused = false,
    string? PauseReason = null,
    DateTime? ResumeAtUtc = null
);

public sealed record HeardAboutOptionView(
    string Code,
    string LabelEn,
    string? LabelEs,
    int SortOrder,
    bool IsActive,
    bool AllowsDetail
);

public sealed record BookingPageAdminView(
    Guid Id,
    string Slug,
    string TitleEn,
    string? TitleEs,
    string DescriptionEn,
    string? DescriptionEs,
    Guid AppointmentTypeId,
    bool IsActive,
    int MinNoticeMinutes,
    int MaxDaysAhead,
    int BufferMinutes,
    int SlotStepMinutes,
    bool RequireEmailVerification,
    int? ReminderHoursBefore,
    IReadOnlyList<int> IcsAlarmMinutes,
    string PhoneField,
    string OfficeSizeField,
    string InterestField,
    string? PrivacyNoticeEn,
    string? PrivacyNoticeEs,
    string? MarketingConsentEn,
    string? MarketingConsentEs,
    string ConsentVersion,
    IReadOnlyList<BookingPageHostView> Hosts,
    IReadOnlyList<HeardAboutOptionView> HeardAboutOptions,
    Guid UpdatedByUserId,
    DateTime UpdatedAtUtc,
    // V2-F7-L01: la versión a mandar en cada cambio de anfitrión (ExpectedVersion).
    long Version,
    // Apagada por pausar al último anfitrión: se reenciende sola al reanudar.
    bool SwitchedOffByHostPause = false
);

/// <summary>La página después de quitar o pausar a un anfitrión y qué pasó con sus demos futuras.</summary>
public sealed record BookingPageHostHandoverResponse(
    BookingPageAdminView Page,
    int Moved,
    int NeedsReschedule,
    int Kept = 0
);

/// <summary>V2-F7-L03: qué pasaría con las demos futuras del anfitrión en esa página, sin tocar nada.</summary>
public sealed record PreviewHostHandoverQuery(
    Guid TenantId,
    Guid PageId,
    Guid HostUserId,
    HostUpcomingPolicy UpcomingPolicy
);

public sealed record BookingPageSummary(
    Guid Id,
    string Slug,
    string TitleEn,
    bool IsActive,
    int ActiveHosts,
    DateTime UpdatedAtUtc
);

public sealed record PublicBookingAdminItem(
    Guid Id,
    string Status,
    DateTime SlotStartUtc,
    int DurationMinutes,
    Guid HostUserId,
    string HostName,
    string Name,
    string? Email,
    string Company,
    string? OfficeSize,
    string? Phone,
    string? Interest,
    string HeardAboutCode,
    string? HeardAboutDetail,
    string EntrySource,
    string? UtmSource,
    string? UtmMedium,
    string? UtmCampaign,
    string? ReferrerDomain,
    string Language,
    string VisitorTimeZone,
    bool MarketingOptIn,
    DateTime CreatedAtUtc,
    DateTime? ConfirmedAtUtc,
    DateTime? CancelledAtUtc,
    string? CancelledBy,
    string? CancelReason,
    DateTime? OutcomeAtUtc,
    // V2-F7-L03: «Needs reschedule»; hasta cuándo puede elegir otra hora.
    DateTime? RescheduleByUtc = null,
    // Solo en «Mis demos»: el enlace de la reunión del anfitrión.
    string? MeetingUrl = null
);

public sealed record PublicBookingListResponse(
    IReadOnlyList<PublicBookingAdminItem> Items,
    int Total,
    int Page,
    int PageSize
);

/// <summary>Un renglón del resumen: la clave estable, su etiqueta (si la tiene) y cuántas.</summary>
public sealed record PublicBookingCount(string Key, string? Label, int Count);

public sealed record PublicBookingSummaryResponse(
    int Total,
    IReadOnlyList<PublicBookingCount> ByStatus,
    IReadOnlyList<PublicBookingCount> ByHeardAbout,
    IReadOnlyList<PublicBookingCount> BySource,
    IReadOnlyList<PublicBookingCount> ByUtmSource
);
