using BuildingBlocks.Domain;

namespace TaxVision.Calendar.Domain.PublicBookings;

/// <summary>Usuario de la plataforma que atiende demos de una página, con su enlace de reunión.</summary>
public sealed class BookingPageHost : BaseEntity
{
    public const int MaxDisplayNameLength = 200;

    private BookingPageHost() { }

    public Guid BookingPageId { get; private set; }

    [UserReference(
        UserReferenceKind.ActiveWork,
        HandledBy = "PublicBookingHostOffboardedConsumer",
        Note = "Se desactiva."
    )]
    public Guid UserId { get; private set; }

    public string DisplayName { get; private set; } = string.Empty;
    public string NotificationEmail { get; private set; } = string.Empty;
    public string MeetingUrl { get; private set; } = string.Empty;
    public int SortOrder { get; private set; }

    /// <summary>P23 (TZ02-H15): zona en la que el anfitrión ve sus demos; null = la de su disponibilidad.</summary>
    public string? TimeZoneId { get; private set; }
    public bool IsActive { get; private set; }

    /// <summary>V2-F7-L04: pausado (vacaciones, licencia). No atiende, pero sigue en la página.</summary>
    public DateTime? PausedAtUtc { get; private set; }
    public string? PauseReason { get; private set; }

    /// <summary>Si la tiene, el job lo devuelve ese día.</summary>
    public DateTime? ResumeAtUtc { get; private set; }

    [UserReference(UserReferenceKind.Provenance, Note = "Quién lo pausó; queda solo mientras dura la pausa.")]
    public Guid? PausedByUserId { get; private set; }

    public bool IsPaused => PausedAtUtc is not null;

    internal static BookingPageHost Create(Guid bookingPageId, Guid userId) =>
        new() { BookingPageId = bookingPageId, UserId = userId };

    internal void Apply(
        string displayName,
        string notificationEmail,
        string meetingUrl,
        int sortOrder,
        bool isActive,
        string? timeZoneId
    )
    {
        TimeZoneId = timeZoneId;
        DisplayName = displayName;
        NotificationEmail = notificationEmail;
        MeetingUrl = meetingUrl;
        SortOrder = sortOrder;
        IsActive = isActive;
        if (isActive)
            EndPause();
    }

    /// <summary>Retiro o baja: deja de atender y la pausa (si la había) termina; el job ya no lo devuelve.</summary>
    internal void Deactivate()
    {
        IsActive = false;
        EndPause();
    }

    internal void Pause(string reason, DateTime? resumeAtUtc, Guid actingUserId, DateTime nowUtc)
    {
        IsActive = false;
        PausedAtUtc = nowUtc;
        PauseReason = reason;
        ResumeAtUtc = resumeAtUtc;
        PausedByUserId = actingUserId;
    }

    internal void Resume()
    {
        IsActive = true;
        EndPause();
    }

    private void EndPause()
    {
        PausedAtUtc = null;
        PauseReason = null;
        ResumeAtUtc = null;
        PausedByUserId = null;
    }
}
