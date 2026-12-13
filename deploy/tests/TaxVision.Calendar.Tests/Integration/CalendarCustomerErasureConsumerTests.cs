using BuildingBlocks.CustomerVisibility;
using BuildingBlocks.Messaging.CustomerIntegrationEvents;
using BuildingBlocks.Web.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.Calendar.Application.Purge;
using TaxVision.Calendar.Domain.Appointments;
using TaxVision.Calendar.Domain.Projections;
using TaxVision.Calendar.Domain.PublicBookings;
using TaxVision.Calendar.Domain.ValueObjects;
using TaxVision.Calendar.Infrastructure.Purge;
using Xunit;

namespace TaxVision.Calendar.Tests.Integration;

/// <summary>PB-07 contra SQL real: el borrado de un cliente quita sus datos de las citas y no toca a otro cliente.</summary>
public sealed class CalendarCustomerErasureConsumerTests : IAsyncLifetime
{
    private static readonly DateTime Now = new(2026, 12, 10, 12, 0, 0, DateTimeKind.Utc);

    private readonly CalendarTemporaryDatabase _database = new();
    private readonly Guid _tenantId = Guid.NewGuid();
    private readonly Guid _customerId = Guid.NewGuid();
    private readonly Guid _otherCustomerId = Guid.NewGuid();
    private readonly Guid _organizer = Guid.NewGuid();

    public Task InitializeAsync() => _database.CreateAsync();

    public Task DisposeAsync() => _database.DropAsync();

    [Fact(Timeout = 120_000)]
    public async Task Erasure_removes_the_customer_from_appointments_and_acknowledges()
    {
        var own = await SeedAsync(_customerId, "Review with Jane Doe");
        var invited = await SeedAsync(null, "Team sync", attendeeCustomerId: _customerId);
        var other = await SeedAsync(_otherCustomerId, "Review with John Roe");
        await SeedDirectoryAsync(_customerId, "Jane Doe");
        await SeedDirectoryAsync(_otherCustomerId, "John Roe");

        var ack = await EraseAsync(attempt: 1);

        Assert.NotNull(ack);
        Assert.Equal("Calendar", ack.Service);
        Assert.Equal(_customerId, ack.CustomerId);
        Assert.Equal(2, ack.AnonymizedRecords);
        Assert.Equal(1, ack.DeletedRecords);

        await using var db = _database.NewContext();
        var ownRow = await LoadAsync(db, own);
        Assert.Equal(CalendarCustomerErasureParticipant.NeutralTitle, ownRow.Title.Value);
        Assert.Null(ownRow.Description);
        Assert.Null(ownRow.Location);
        Assert.All(ownRow.Attendees, a => Assert.Null(a.Snapshot.Email));
        Assert.DoesNotContain(ownRow.Attendees, a => a.Snapshot.DisplayName == "Jane Doe");

        var invitedRow = await LoadAsync(db, invited);
        Assert.Equal("Team sync", invitedRow.Title.Value);
        var erasedAttendee = Assert.Single(invitedRow.Attendees, a => a.CustomerId == _customerId);
        Assert.Equal(CustomerErasureAcknowledgement.ErasedDisplayName, erasedAttendee.Snapshot.DisplayName);
        Assert.Null(erasedAttendee.Snapshot.Email);

        var otherRow = await LoadAsync(db, other);
        Assert.Equal("Review with John Roe", otherRow.Title.Value);
        Assert.Equal("Private notes", otherRow.Description);
        Assert.Contains(otherRow.Attendees, a => a.Snapshot.Email == "client@example.com");

        var directory = await db
            .CustomerDirectoryEntries.IgnoreQueryFilters()
            .Where(e => e.TenantId == _tenantId)
            .ToListAsync();
        Assert.Equal(_otherCustomerId, Assert.Single(directory).CustomerId);
    }

    [Fact(Timeout = 120_000)]
    public async Task An_open_public_booking_of_the_client_is_cancelled_without_notice_and_anonymized()
    {
        var own = await SeedAsync(_customerId, "Review with Jane Doe");
        var other = await SeedAsync(_otherCustomerId, "Review with John Roe");
        var ownBooking = await SeedBookingAsync(own, hour: 0);
        var otherBooking = await SeedBookingAsync(other, hour: 1);

        var ack = await EraseAsync(attempt: 1);

        Assert.NotNull(ack);
        Assert.Equal(2, ack.AnonymizedRecords);
        await using var db = _database.NewContext();
        var erased = await db.PublicBookings.IgnoreQueryFilters().SingleAsync(b => b.Id == ownBooking);
        Assert.Equal(PublicBookingStatus.Cancelled, erased.Status);
        Assert.Equal(PublicBooking.AnonymizedName, erased.Name);
        Assert.Null(erased.Email);
        Assert.Null(erased.Phone);
        var kept = await db.PublicBookings.IgnoreQueryFilters().SingleAsync(b => b.Id == otherBooking);
        Assert.Equal(PublicBookingStatus.Confirmed, kept.Status);
        Assert.NotNull(kept.Email);
    }

    [Fact(Timeout = 120_000)]
    public async Task A_late_assignment_snapshot_does_not_bring_the_client_back()
    {
        await EraseAsync(attempt: 1);

        await using (var db = _database.NewContext())
            await CustomerAssignmentsProjectionConsumer.Handle(
                new CustomerAssignmentsChangedIntegrationEvent
                {
                    TenantId = _tenantId,
                    CustomerId = _customerId,
                    AssigneeUserIds = [Guid.NewGuid()],
                    Version = DateTime.UtcNow.AddDays(1),
                },
                new CustomerAssignmentProjectionStore(db),
                db,
                new CorrelationContext(),
                CancellationToken.None
            );

        await using var check = _database.NewContext();
        Assert.False(
            await check
                .Set<CustomerAssignmentProjection>()
                .IgnoreQueryFilters()
                .AnyAsync(a => a.TenantId == _tenantId && a.CustomerId == _customerId && a.UserId != Guid.Empty)
        );
    }

    [Fact(Timeout = 120_000)]
    public async Task Second_request_changes_nothing_and_acknowledges_again()
    {
        await SeedAsync(_customerId, "Review with Jane Doe");
        await EraseAsync(attempt: 1);

        var retry = await EraseAsync(attempt: 2);

        Assert.NotNull(retry);
        Assert.Equal(0, retry.AnonymizedRecords);
        Assert.Equal(0, retry.DeletedRecords);
    }

    private async Task<CustomerErasureStepCompletedIntegrationEvent?> EraseAsync(int attempt)
    {
        await using var db = _database.NewContext();
        return await CalendarCustomerErasureConsumer.Handle(
            new CustomerErasureRequestedIntegrationEvent
            {
                TenantId = _tenantId,
                CustomerId = _customerId,
                ErasureId = Guid.NewGuid(),
                RequestedByUserId = _organizer,
                RequestedAtUtc = Now,
                Attempt = attempt,
            },
            new CalendarCustomerErasureParticipant(db),
            db,
            NullLogger<CustomerErasureRequestedIntegrationEvent>.Instance,
            CancellationToken.None
        );
    }

    private static Task<Appointment> LoadAsync(Infrastructure.Persistence.CalendarDbContext db, Guid id) =>
        db.Appointments.IgnoreQueryFilters().Include(a => a.Attendees).SingleAsync(a => a.Id == id);

    private async Task<Guid> SeedAsync(Guid? customerId, string title, Guid? attendeeCustomerId = null)
    {
        var attendeeOwner = attendeeCustomerId ?? customerId!.Value;
        var timing = EventTiming.PointInTimeOf(Now.AddDays(2), Now.AddDays(2).AddHours(1), "America/New_York").Value;
        var appointment = Appointment
            .Schedule(
                _tenantId,
                AppointmentTitle.Create(title).Value,
                timing,
                Guid.NewGuid(),
                _organizer,
                Now,
                description: "Private notes",
                location: Location.Create("12 Main St").Value,
                customerId: customerId,
                attendees:
                [
                    new InitialAttendee(
                        AttendeeKind.Customer,
                        null,
                        attendeeOwner,
                        AttendeeSnapshot
                            .Create(attendeeOwner == _customerId ? "Jane Doe" : "John Roe", "client@example.com")
                            .Value,
                        true
                    ),
                ]
            )
            .Value;
        await using var db = _database.NewContext();
        db.Appointments.Add(appointment);
        await db.SaveChangesAsync();
        return appointment.Id;
    }

    private async Task<Guid> SeedBookingAsync(Guid appointmentId, int hour)
    {
        var booking = PublicBooking
            .Request(
                _tenantId,
                Guid.NewGuid(),
                Domain.PublicBookingTests.Data(),
                Now.AddDays(2).AddHours(hour),
                30,
                _organizer,
                Guid.NewGuid().ToString(),
                requiresVerification: false,
                holdMinutes: 10,
                Now
            )
            .Value.Booking;
        Assert.True(booking.Confirm(_organizer, appointmentId, Now).IsSuccess);
        await using var db = _database.NewContext();
        db.PublicBookings.Add(booking);
        await db.SaveChangesAsync();
        return booking.Id;
    }

    private async Task SeedDirectoryAsync(Guid customerId, string name)
    {
        await using var db = _database.NewContext();
        db.CustomerDirectoryEntries.Add(
            CustomerDirectoryEntry.Create(_tenantId, customerId, name, CustomerDirectoryStatus.Active, Now)
        );
        await db.SaveChangesAsync();
    }
}
