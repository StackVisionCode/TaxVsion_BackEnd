using BuildingBlocks.Messaging.CalendarIntegrationEvents;
using TaxVision.Calendar.Application.PublicBookings;
using TaxVision.Calendar.Application.PublicBookings.Platform;
using TaxVision.Calendar.Domain.Appointments;
using TaxVision.Calendar.Domain.PublicBookings;
using TaxVision.Calendar.Tests.TestDoubles;
using Xunit;

namespace TaxVision.Calendar.Tests.Application;

/// <summary>
/// V2-F7-L03 (DV2-07): el traspaso reparte a la misma hora; la demo que nadie puede tomar queda «para reprogramar»,
/// el prospecto elige otra hora con su enlace y, si no lo hace en el plazo de la página, se cancela sola.
/// </summary>
public sealed class HostHandoverTests
{
    private readonly DemoHostKit _kit = new();

    [Fact]
    public async Task Unassignable_demo_becomes_needs_reschedule_and_notifies()
    {
        var page = _kit.ActivePage(_kit.Ana, _kit.Ben);
        var slots = await _kit.SlotsAsync();
        var booking = await _kit.ConfirmAsync(_kit.Ana, slots[0]);
        await _kit.ConfirmAsync(_kit.Ben, slots[0]);
        _kit.Bus.Published.Clear();

        var removed = await RemoveAnaAsync(page);

        Assert.True(removed.IsSuccess, removed.IsFailure ? removed.Error.Code : null);
        Assert.Equal((0, 1), (removed.Value.Moved, removed.Value.NeedsReschedule));
        Assert.Equal(PublicBookingStatus.NeedsReschedule, booking.Status);
        Assert.InRange(
            booking.RescheduleDeadlineUtc!.Value,
            DateTime.UtcNow.AddHours(71.9),
            DateTime.UtcNow.AddHours(72)
        );
        Assert.Equal(AppointmentStatus.Cancelled, _kit.AppointmentOf(booking).Status);
        var notice = Assert.Single(_kit.Bus.Published.OfType<PublicBookingNeedsRescheduleIntegrationEvent>());
        Assert.Equal((booking.Id, booking.RescheduleDeadlineUtc.Value), (notice.BookingId, notice.RescheduleByUtc));
        Assert.Empty(_kit.Bus.Published.OfType<PublicBookingCancelledIntegrationEvent>());
    }

    [Fact]
    public async Task Preview_has_no_side_effects()
    {
        var page = _kit.ActivePage(_kit.Ana, _kit.Ben);
        var slots = await _kit.SlotsAsync();
        var stuck = await _kit.ConfirmAsync(_kit.Ana, slots[0]);
        await _kit.ConfirmAsync(_kit.Ben, slots[0]);
        var movable = await _kit.ConfirmAsync(_kit.Ana, slots.First(s => s >= slots[0].AddHours(3)));
        _kit.Bus.Published.Clear();
        var saves = _kit.UnitOfWork.Saves;

        var preview = await PreviewHostHandoverHandler.Handle(
            new PreviewHostHandoverQuery(DemoHostKit.Tenant, page.Id, _kit.Ana, HostUpcomingPolicy.Handover),
            _kit.Store,
            _kit.Handover(),
            default
        );

        Assert.True(preview.IsSuccess, preview.IsFailure ? preview.Error.Code : null);
        Assert.Equal((1, 1, 0), (preview.Value.Moved, preview.Value.NeedsReschedule, preview.Value.Kept));
        Assert.Contains(preview.Value.Items, i => i.BookingId == stuck.Id && i.Outcome == "NeedsReschedule");
        Assert.Contains(
            preview.Value.Items,
            i => i.BookingId == movable.Id && i.Outcome == "Moved" && i.ToHostUserId == _kit.Ben
        );
        Assert.Equal(saves, _kit.UnitOfWork.Saves);
        Assert.Empty(_kit.Bus.Published);
        Assert.All(
            [stuck, movable],
            b => Assert.Equal((_kit.Ana, PublicBookingStatus.Confirmed), (b.HostUserId, b.Status))
        );
        Assert.NotNull(page.FindActiveHost(_kit.Ana));
    }

    [Fact]
    public async Task Preview_items_carry_no_visitor_data()
    {
        Assert.Equal(
            ["BookingId", "SlotStartUtc", "DurationMinutes", "Outcome", "ToHostUserId"],
            typeof(HostHandoverPreviewItem).GetProperties().Select(p => p.Name)
        );
        await Task.CompletedTask;
    }

    [Fact]
    public async Task The_visitor_picks_a_new_time_with_a_free_host()
    {
        var page = _kit.ActivePage(_kit.Ana, _kit.Ben);
        var slots = await _kit.SlotsAsync();
        var booking = await _kit.ConfirmAsync(_kit.Ana, slots[0]);
        await _kit.ConfirmAsync(_kit.Ben, slots[0]);
        _kit.Bus.Published.Clear();
        await RemoveAnaAsync(page);
        var notice = Assert.Single(_kit.Bus.Published.OfType<PublicBookingNeedsRescheduleIntegrationEvent>());
        var token = _kit.TokenOf(notice.ProtectedManagementToken, booking);
        var view = ViewPublicBookingHandler.ViewOf(page, booking, DateTime.UtcNow);
        Assert.True(view.CanChange);
        Assert.Equal(booking.RescheduleDeadlineUtc, view.RescheduleByUtc);
        var later = slots.First(s => s >= slots[0].AddHours(3));

        var moved = await ReschedulePublicBookingHandler.Handle(
            new ReschedulePublicBookingCommand(token, later),
            _kit.Store,
            _kit.Store,
            _kit.Appointments,
            _kit.Scheduler(),
            _kit.Notices(),
            _kit.UnitOfWork,
            _kit.Bus,
            default
        );

        Assert.True(moved.IsSuccess, moved.IsFailure ? moved.Error.Code : null);
        Assert.Equal(
            (PublicBookingStatus.Confirmed, _kit.Ben, later),
            (booking.Status, booking.HostUserId, booking.SlotStartUtc)
        );
        Assert.Null(booking.RescheduleDeadlineUtc);
        Assert.Equal(AppointmentStatus.Confirmed, _kit.AppointmentOf(booking).Status);
        Assert.Equal(_kit.Ben, _kit.AppointmentOf(booking).OrganizerUserId);
        Assert.Single(_kit.Bus.Published.OfType<PublicBookingConfirmedIntegrationEvent>());
    }

    [Fact]
    public async Task Unrescheduled_demo_is_cancelled_after_the_deadline_without_mailing_the_old_host()
    {
        var page = _kit.ActivePage(_kit.Ana, _kit.Ben);
        var slots = await _kit.SlotsAsync();
        var booking = await _kit.ConfirmAsync(_kit.Ana, slots[0]);
        await _kit.ConfirmAsync(_kit.Ben, slots[0]);
        await RemoveAnaAsync(page);
        var target = new PublicBookingRef(DemoHostKit.Tenant, booking.Id);

        var early = await PublicBookingMaintenance.CancelUnrescheduledAsync(
            target,
            _kit.Store,
            _kit.Store,
            _kit.Notices(),
            DateTime.UtcNow.AddHours(1),
            default
        );
        var due = await PublicBookingMaintenance.CancelUnrescheduledAsync(
            target,
            _kit.Store,
            _kit.Store,
            _kit.Notices(),
            DateTime.UtcNow.AddHours(73),
            default
        );

        Assert.Null(early);
        Assert.NotNull(due);
        Assert.Equal(PublicBookingStatus.Cancelled, booking.Status);
        Assert.Equal(("Staff", string.Empty), (due.CancelledBy, due.Host.NotificationEmail));
        Assert.Empty(booking.DomainEvents);
    }

    private Task<BuildingBlocks.Results.Result<BookingPageHostHandoverResponse>> RemoveAnaAsync(BookingPage page) =>
        RemoveBookingPageHostHandler.Handle(
            new RemoveBookingPageHostCommand(
                DemoHostKit.Tenant,
                _kit.Admin,
                page.Id,
                _kit.Ana,
                DemoHostKit.Reason,
                HostUpcomingPolicy.Handover,
                page.Version,
                OperatorStamps.Operator
            ),
            _kit.Store,
            _kit.Handover(),
            _kit.UnitOfWork,
            _kit.Bus,
            default
        );
}
