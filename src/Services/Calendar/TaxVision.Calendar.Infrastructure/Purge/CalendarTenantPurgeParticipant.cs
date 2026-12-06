using BuildingBlocks.CustomerVisibility;
using BuildingBlocks.Messaging.TenantIntegrationEvents;
using BuildingBlocks.Tenancy;
using BuildingBlocks.TenantTimeZones;
using Microsoft.EntityFrameworkCore;
using TaxVision.Calendar.Domain.Appointments;
using TaxVision.Calendar.Domain.Availability;
using TaxVision.Calendar.Domain.Backfill;
using TaxVision.Calendar.Domain.Booking;
using TaxVision.Calendar.Domain.Feeds;
using TaxVision.Calendar.Domain.Office;
using TaxVision.Calendar.Domain.Permissions;
using TaxVision.Calendar.Domain.Projections;
using TaxVision.Calendar.Domain.PublicBookings;
using TaxVision.Calendar.Domain.RateLimiting;
using TaxVision.Calendar.Domain.Types;
using TaxVision.Calendar.Infrastructure.Persistence;

namespace TaxVision.Calendar.Infrastructure.Purge;

/// <summary>
/// V2-F5-L11: borra en la base de Calendar todo lo de una oficina purgada, hijas primero. Las páginas de reservas de la
/// plataforma son del tenant plataforma y nunca se tocan.
/// </summary>
public sealed class CalendarTenantPurgeParticipant(CalendarDbContext db) : ITenantPurgeParticipant
{
    public const string ServiceName = "Calendar";

    public string Service => ServiceName;

    /// <summary>Tablas que se borran, en el orden del borrado.</summary>
    public static IReadOnlyList<Type> PurgedEntities { get; } =
    [
        typeof(AppointmentAttendee),
        typeof(AppointmentException),
        typeof(StartingSoonNotice),
        typeof(BookingRequest),
        typeof(PublicBooking),
        typeof(Appointment),
        typeof(BookingPageHeardAboutOption),
        typeof(BookingPageHost),
        typeof(BookingPage),
        typeof(AppointmentType),
        typeof(AvailabilityRule),
        typeof(BlockedTime),
        typeof(BookingPolicy),
        typeof(CalendarFeedToken),
        typeof(OfficeScheduleProjection),
        typeof(OfficeTimeZoneChange),
        typeof(CustomerDirectoryEntry),
        typeof(TenantBackfillState),
        typeof(UserPermissionsProjection),
        typeof(RolePermissionsProjection),
        typeof(TenantPlanCodeProjection),
        typeof(CustomerAssignmentProjection),
        typeof(TenantTimeZoneProjection),
    ];

    /// <summary>Calendar no conserva nada de la oficina.</summary>
    public static IReadOnlyDictionary<Type, string> RetainedEntities { get; } = new Dictionary<Type, string>();

    public async Task<TenantPurgeOutcome> PurgeAsync(Guid tenantId, CancellationToken ct)
    {
        if (tenantId == PlatformTenant.Id)
            return new TenantPurgeOutcome(0);

        var appointments = db.Appointments.IgnoreQueryFilters().Where(a => a.TenantId == tenantId).Select(a => a.Id);
        var pages = db.BookingPages.IgnoreQueryFilters().Where(p => p.TenantId == tenantId).Select(p => p.Id);

        long deleted = 0;
        deleted += await db.Set<AppointmentAttendee>()
            .Where(a => appointments.Contains(a.AppointmentId))
            .ExecuteDeleteAsync(ct);
        deleted += await Delete<AppointmentException>(tenantId, ct);
        deleted += await Delete<StartingSoonNotice>(tenantId, ct);
        deleted += await Delete<BookingRequest>(tenantId, ct);
        deleted += await Delete<PublicBooking>(tenantId, ct);
        deleted += await Delete<Appointment>(tenantId, ct);
        deleted += await db.Set<BookingPageHeardAboutOption>()
            .Where(o => pages.Contains(o.BookingPageId))
            .ExecuteDeleteAsync(ct);
        deleted += await db.Set<BookingPageHost>().Where(h => pages.Contains(h.BookingPageId)).ExecuteDeleteAsync(ct);
        deleted += await Delete<BookingPage>(tenantId, ct);
        deleted += await Delete<AppointmentType>(tenantId, ct);
        deleted += await Delete<AvailabilityRule>(tenantId, ct);
        deleted += await Delete<BlockedTime>(tenantId, ct);
        deleted += await Delete<BookingPolicy>(tenantId, ct);
        deleted += await Delete<CalendarFeedToken>(tenantId, ct);
        deleted += await Delete<OfficeScheduleProjection>(tenantId, ct);
        deleted += await Delete<OfficeTimeZoneChange>(tenantId, ct);
        deleted += await Delete<CustomerDirectoryEntry>(tenantId, ct);
        deleted += await Delete<TenantBackfillState>(tenantId, ct);
        deleted += await Delete<UserPermissionsProjection>(tenantId, ct);
        deleted += await Delete<RolePermissionsProjection>(tenantId, ct);
        deleted += await Delete<TenantPlanCodeProjection>(tenantId, ct);
        deleted += await Delete<CustomerAssignmentProjection>(tenantId, ct);
        deleted += await Delete<TenantTimeZoneProjection>(tenantId, ct);
        return new TenantPurgeOutcome(deleted);
    }

    private Task<int> Delete<T>(Guid tenantId, CancellationToken ct)
        where T : class =>
        db.Set<T>()
            .IgnoreQueryFilters()
            .Where(e => EF.Property<Guid>(e, "TenantId") == tenantId)
            .ExecuteDeleteAsync(ct);
}
