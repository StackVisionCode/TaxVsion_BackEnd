using BuildingBlocks.Results;

namespace TaxVision.Calendar.Domain.PublicBookings;

/// <summary>Errores de la configuración de una página de reservas pública.</summary>
public static class BookingPageErrors
{
    public static readonly Error NotFound = new("Calendar.BookingPage.NotFound", "The booking page was not found.");

    public static readonly Error TenantNotAllowed = new(
        "Calendar.BookingPage.TenantNotAllowed",
        "Public booking pages belong to the platform."
    );

    public static readonly Error SlugTaken = new(
        "Calendar.BookingPage.SlugTaken",
        "Another page already uses that name."
    );

    public static readonly Error HostNotFound = new(
        "Calendar.BookingPage.HostNotFound",
        "We couldn't find that user in the platform. Try again in a moment."
    );

    public static readonly Error HostInactive = new(
        "Calendar.BookingPage.HostInactive",
        "That user is no longer active."
    );

    public static readonly Error SlugInvalid = new(
        "Calendar.BookingPage.SlugInvalid",
        "Use 3 to 40 lowercase letters, numbers or hyphens."
    );

    public static readonly Error TextRequired = new(
        "Calendar.BookingPage.TextRequired",
        "The English text is required."
    );

    public static readonly Error TextTooLong = new("Calendar.BookingPage.TextTooLong", "The text is too long.");

    public static readonly Error TypeNotUsable = new(
        "Calendar.BookingPage.TypeNotUsable",
        "Use an active, in-person appointment type that blocks conflicts."
    );

    public static readonly Error RulesOutOfRange = new(
        "Calendar.BookingPage.RulesOutOfRange",
        "Notice up to 14 days, window 1 to 365 days, buffer up to 240 minutes, a slot step of 5, 10, 15, 20, 30 or 60 minutes, a reminder of 1 to 168 hours and up to 3 alarms of 1 minute to 7 days."
    );

    public static readonly Error TooManyHosts = new(
        "Calendar.BookingPage.TooManyHosts",
        "A page can have up to 20 hosts."
    );

    public static readonly Error DuplicatedHost = new(
        "Calendar.BookingPage.DuplicatedHost",
        "Each host can appear only once."
    );

    public static readonly Error HostNameInvalid = new(
        "Calendar.BookingPage.HostNameInvalid",
        "Each host needs a display name of up to 200 characters."
    );

    public static readonly Error EmailInvalid = new(
        "Calendar.BookingPage.EmailInvalid",
        "Enter a valid email address."
    );

    public static readonly Error HostTimeZoneInvalid = new(
        "Calendar.BookingPage.HostTimeZoneInvalid",
        "The host time zone must be an IANA time zone such as \"America/New_York\"."
    );

    public static readonly Error MeetingUrlInvalid = new(
        "Calendar.BookingPage.MeetingUrlInvalid",
        "Each host needs an https meeting link of up to 300 characters."
    );

    public static readonly Error NoActiveHost = new(
        "Calendar.BookingPage.NoActiveHost",
        "An active page needs at least one active host."
    );

    public static readonly Error TooManyOptions = new(
        "Calendar.BookingPage.TooManyOptions",
        "A page can have up to 30 answers for \"How did you hear about us?\"."
    );

    public static readonly Error DuplicatedOption = new(
        "Calendar.BookingPage.DuplicatedOption",
        "Each answer code can appear only once."
    );

    public static readonly Error OptionCodeInvalid = new(
        "Calendar.BookingPage.OptionCodeInvalid",
        "Answer codes use 2 to 40 lowercase letters, numbers or underscores, starting with a letter."
    );

    public static readonly Error OptionLabelInvalid = new(
        "Calendar.BookingPage.OptionLabelInvalid",
        "Each answer needs an English label of up to 100 characters."
    );

    public static readonly Error NoHeardAboutOption = new(
        "Calendar.BookingPage.NoHeardAboutOption",
        "An active page needs at least one active answer for \"How did you hear about us?\"."
    );

    public static readonly Error NoConsent = new(
        "Calendar.BookingPage.NoConsent",
        "An active page needs the privacy notice and the marketing consent text."
    );

    public static readonly Error ConsentVersionInvalid = new(
        "Calendar.BookingPage.ConsentVersionInvalid",
        "The consent version is required and up to 40 characters."
    );

    public static readonly Error StaleVersion = new(
        "Calendar.BookingPage.StaleVersion",
        "Someone else changed this page. Reload it and try again."
    );

    public static readonly Error HostNotOnPage = new(
        "Calendar.BookingPage.HostNotOnPage",
        "That user is not a host of this page."
    );

    public static readonly Error ReasonInvalid = new(
        "Calendar.BookingPage.ReasonInvalid",
        "A reason of 10 to 500 characters is required."
    );

    public static readonly Error HandoverSettingsOutOfRange = new(
        "Calendar.BookingPage.HandoverSettingsOutOfRange",
        "Use a load window of 1 to 60 days and a reschedule deadline of 24 to 336 hours."
    );

    public static readonly Error HostAlreadyPaused = new(
        "Calendar.BookingPage.HostAlreadyPaused",
        "This host is already paused or no longer active."
    );

    public static readonly Error HostNotPaused = new("Calendar.BookingPage.HostNotPaused", "This host is not paused.");

    public static readonly Error ResumeDateInvalid = new(
        "Calendar.BookingPage.ResumeDateInvalid",
        "The return date must be in the future and within a year."
    );

    public static readonly Error RemoveAlwaysHandsOver = new(
        "Calendar.BookingPage.RemoveAlwaysHandsOver",
        "Removing a host always hands their upcoming demos over."
    );

    public static readonly Error TimeOffInvalid = new(
        "Calendar.BookingPage.TimeOffInvalid",
        "Time off must end after it starts, end in the future and last 90 days at most."
    );

    public static readonly Error TimeOffNotFound = new(
        "Calendar.BookingPage.TimeOffNotFound",
        "That time off was not found for this host."
    );
}
