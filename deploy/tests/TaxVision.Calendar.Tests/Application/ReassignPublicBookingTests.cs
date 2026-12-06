using BuildingBlocks.Messaging.CalendarIntegrationEvents;
using TaxVision.Calendar.Application.Platform;
using TaxVision.Calendar.Application.PublicBookings.Platform;
using TaxVision.Calendar.Tests.TestDoubles;
using Xunit;

namespace TaxVision.Calendar.Tests.Application;

/// <summary>
/// V2-F7-L05: el equipo pasa una demo a otro anfitrión a la misma hora, solo si está libre (sin forzar). El
/// prospecto recibe el enlace nuevo y los dos anfitriones se enteran.
/// </summary>
public sealed class ReassignPublicBookingTests
{
    private readonly DemoHostKit _kit = new();

    [Fact]
    public async Task Target_must_be_free_at_that_time()
    {
        _kit.ActivePage(_kit.Ana, _kit.Ben, _kit.Cy);
        var slots = await _kit.SlotsAsync();
        var booking = await _kit.ConfirmAsync(_kit.Ana, slots[0]);
        await _kit.ConfirmAsync(_kit.Ben, slots[0]);
        _kit.Bus.Published.Clear();

        var busy = await ReassignAsync(booking.Id, _kit.Ben);
        Assert.Equal("Calendar.PublicBooking.HostNotFree", busy.Error.Code);
        Assert.Equal(_kit.Ana, booking.HostUserId);
        Assert.Empty(_kit.Bus.Published);

        var reassigned = await ReassignAsync(booking.Id, _kit.Cy);

        Assert.True(reassigned.IsSuccess, reassigned.IsFailure ? reassigned.Error.Code : null);
        Assert.Equal((_kit.Cy, slots[0]), (booking.HostUserId, booking.SlotStartUtc));
        Assert.Equal(_kit.Cy, _kit.AppointmentOf(booking).OrganizerUserId);
        var notice = Assert.Single(_kit.Bus.Published.OfType<PublicBookingRescheduledIntegrationEvent>());
        Assert.Equal((_kit.Cy, _kit.Ana), (notice.Host.UserId, notice.PreviousHost?.UserId));
        Assert.Equal(DemoHostKit.Reason, notice.Reason);
        Assert.Equal(
            CalendarOperatorAudit.PublicBookingReassigned,
            OperatorStamps.SingleAudit(_kit.Bus.Published).Action
        );
    }

    [Fact]
    public async Task Needs_a_reason_and_another_host_of_the_page()
    {
        _kit.ActivePage(_kit.Ana, _kit.Ben);
        var booking = await _kit.ConfirmAsync(_kit.Ana, (await _kit.SlotsAsync())[0]);

        Assert.Equal(
            "Calendar.BookingPage.ReasonInvalid",
            (await ReassignAsync(booking.Id, _kit.Ben, reason: "short")).Error.Code
        );
        Assert.Equal("Calendar.PublicBooking.HostNotFree", (await ReassignAsync(booking.Id, _kit.Ana)).Error.Code);
        Assert.Equal("Calendar.PublicBooking.HostNotFree", (await ReassignAsync(booking.Id, _kit.Cy)).Error.Code);
        Assert.Equal(_kit.Ana, booking.HostUserId);
    }

    private Task<BuildingBlocks.Results.Result<PublicBookingAdminItem>> ReassignAsync(
        Guid bookingId,
        Guid toHost,
        string reason = DemoHostKit.Reason
    ) =>
        ReassignPublicBookingHandler.Handle(
            new ReassignPublicBookingCommand(
                DemoHostKit.Tenant,
                _kit.Admin,
                bookingId,
                toHost,
                reason,
                OperatorStamps.Operator
            ),
            _kit.Store,
            _kit.Store,
            _kit.Appointments,
            _kit.Scheduler(),
            _kit.Notices(),
            _kit.UnitOfWork,
            _kit.Bus,
            default
        );
}
