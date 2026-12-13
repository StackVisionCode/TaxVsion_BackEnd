using BuildingBlocks.CustomerVisibility;
using BuildingBlocks.Messaging.CustomerIntegrationEvents;
using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using TaxVision.Calendar.Domain.Booking;
using TaxVision.Calendar.Domain.ValueObjects;
using TaxVision.Calendar.Infrastructure.Persistence;

namespace TaxVision.Calendar.Infrastructure.Purge;

/// <summary>
/// PB-07: las citas del cliente borrado quedan en la agenda del equipo, pero sin su nombre ni correo; las que eran
/// suyas, también sin título, notas ni lugar. Las reservas públicas de esas citas se anonimizan; las abiertas antes se
/// cancelan sin avisar al cliente. Se borran
/// su ficha en el directorio, su asignación proyectada y sus marcas de idempotencia del portal.
/// </summary>
public sealed class CalendarCustomerErasureParticipant(CalendarDbContext db) : ICustomerErasureParticipant
{
    public const string NeutralTitle = "Client appointment";

    public string Service => CalendarTenantPurgeParticipant.ServiceName;

    public async Task<CustomerErasureOutcome> EraseAsync(Guid tenantId, Guid customerId, CancellationToken ct)
    {
        if (tenantId == PlatformTenant.Id || tenantId == Guid.Empty || customerId == Guid.Empty)
            return new CustomerErasureOutcome(0, 0);

        var title = AppointmentTitle.Create(NeutralTitle).Value;
        var erased = AttendeeSnapshot.Create(CustomerErasureAcknowledgement.ErasedDisplayName, null).Value;
        var nowUtc = DateTime.UtcNow;

        var appointments = await db
            .Appointments.IgnoreQueryFilters()
            .Include(a => a.Attendees)
            .Include(a => a.Exceptions)
            .Where(a =>
                a.TenantId == tenantId
                && (a.CustomerId == customerId || a.Attendees.Any(at => at.CustomerId == customerId))
            )
            .AsSplitQuery()
            .ToListAsync(ct);

        long anonymized = 0;
        foreach (var appointment in appointments)
        {
            if (appointment.ForgetCustomer(customerId, title, erased))
                anonymized++;
        }

        // Reserva pública de una cita del cliente: la abierta se cancela sin correo y después se anonimiza.
        var appointmentIds = appointments.Select(a => a.Id).ToList();
        var bookings = await db
            .PublicBookings.IgnoreQueryFilters()
            .Where(b =>
                b.TenantId == tenantId
                && b.AppointmentId != null
                && appointmentIds.Contains(b.AppointmentId.Value)
                && b.AnonymizedAtUtc == null
            )
            .ToListAsync(ct);
        foreach (var booking in bookings)
        {
            if (booking.EraseForDeletedCustomer(nowUtc))
                anonymized++;
        }

        long deleted = 0;
        deleted += await db
            .CustomerDirectoryEntries.IgnoreQueryFilters()
            .Where(e => e.TenantId == tenantId && e.CustomerId == customerId)
            .ExecuteDeleteAsync(ct);
        // Deja la marca de borrado: un snapshot de asignaciones tardío no lo vuelve a crear.
        deleted += await CustomerAssignmentErasure.ForgetCustomerAsync(db, tenantId, customerId, ct);
        deleted += await db.Set<BookingRequest>()
            .IgnoreQueryFilters()
            .Where(r => r.TenantId == tenantId && r.CustomerId == customerId)
            .ExecuteDeleteAsync(ct);

        return new CustomerErasureOutcome(anonymized, deleted);
    }
}
