using TaxVision.Calendar.Application.Appointments.Abstractions;
using TaxVision.Calendar.Application.PublicBookings.Platform;
using TaxVision.Calendar.Tests.TestDoubles;
using Xunit;

namespace TaxVision.Calendar.Tests.Application;

/// <summary>V2-F7-L02 (DV2-06): cada demo va al anfitrión libre con menos demos confirmadas en la ventana de la página.</summary>
public sealed class PublicBookingSchedulerTests
{
    private readonly DemoHostKit _kit = new();

    [Fact]
    public async Task Picks_the_least_loaded_free_host()
    {
        _kit.ActivePage(_kit.Ana, _kit.Ben);
        var slots = await _kit.SlotsAsync();
        await _kit.ConfirmAsync(_kit.Ana, slots[0]);
        await _kit.ConfirmAsync(_kit.Ana, slots[4]);

        var chosen = await ClaimAsync(slots[8]);

        Assert.Equal(_kit.Ben, chosen);
    }

    [Fact]
    public async Task Ties_break_by_sort_order()
    {
        _kit.ActivePage(_kit.Ben, _kit.Ana);
        var slots = await _kit.SlotsAsync();
        await _kit.ConfirmAsync(_kit.Ana, slots[0]);
        await _kit.ConfirmAsync(_kit.Ben, slots[1]);

        Assert.Equal(_kit.Ben, await ClaimAsync(slots[6]));
    }

    [Fact]
    public async Task Keeps_stable_lock_order()
    {
        _kit.ActivePage(_kit.Ana, _kit.Ben, _kit.Cy);
        var slots = await _kit.SlotsAsync();
        await _kit.ConfirmAsync(_kit.Ana, slots[0]);
        await _kit.ConfirmAsync(_kit.Ben, slots[1]);
        var locks = new RecordingLock();

        var chosen = await ClaimAsync(slots[6], locks);

        Assert.Equal(_kit.Cy, chosen);
        Assert.Equal([_kit.Ana, _kit.Ben, _kit.Cy], locks.Order);
    }

    [Fact]
    public async Task The_load_window_comes_from_the_page()
    {
        var page = _kit.ActivePage(_kit.Ana, _kit.Ben);
        var slots = await _kit.SlotsAsync();
        var later = slots.Where(s => s > DateTime.UtcNow.AddDays(3)).ToList();
        await _kit.ConfirmAsync(_kit.Ana, later[0]);
        Assert.True(page.ChangeHandoverSettings(1, 72, _kit.Admin, DateTime.UtcNow).IsSuccess);

        // Su demo queda fuera de la ventana de un día: empate, gana el primero por orden.
        Assert.Equal(_kit.Ana, await ClaimAsync(slots[0]));
    }

    [Fact]
    public async Task Handover_settings_are_read_and_changed_with_a_reason()
    {
        var page = _kit.ActivePage(_kit.Ana);

        var read = await GetBookingPageHandoverSettingsHandler.Handle(
            new GetBookingPageHandoverSettingsQuery(DemoHostKit.Tenant, page.Id),
            _kit.Store,
            default
        );
        var noReason = await ChangeBookingPageHandoverSettingsHandler.Handle(
            new ChangeBookingPageHandoverSettingsCommand(
                DemoHostKit.Tenant,
                _kit.Admin,
                page.Id,
                14,
                48,
                null,
                page.Version
            ),
            _kit.Store,
            _kit.UnitOfWork,
            _kit.Bus,
            default
        );
        var changed = await ChangeBookingPageHandoverSettingsHandler.Handle(
            new ChangeBookingPageHandoverSettingsCommand(
                DemoHostKit.Tenant,
                _kit.Admin,
                page.Id,
                14,
                48,
                DemoHostKit.Reason,
                page.Version,
                OperatorStamps.Operator
            ),
            _kit.Store,
            _kit.UnitOfWork,
            _kit.Bus,
            default
        );

        Assert.Equal((7, 72), (read.Value.LoadWindowDays, read.Value.RescheduleDeadlineHours));
        Assert.Equal("Calendar.BookingPage.ReasonInvalid", noReason.Error.Code);
        Assert.Equal((14, 48), (changed.Value.LoadWindowDays, changed.Value.RescheduleDeadlineHours));
        var audit = OperatorStamps.SingleAudit(_kit.Bus.Published);
        Assert.Contains("\"loadWindowDays\":7", audit.BeforeJson);
        Assert.Contains("\"loadWindowDays\":14", audit.AfterJson);
    }

    [Fact]
    public void Handover_settings_stay_in_range()
    {
        var page = _kit.ActivePage(_kit.Ana);

        Assert.Equal(
            "Calendar.BookingPage.HandoverSettingsOutOfRange",
            page.ChangeHandoverSettings(0, 72, _kit.Admin, DateTime.UtcNow).Error.Code
        );
        Assert.Equal(
            "Calendar.BookingPage.HandoverSettingsOutOfRange",
            page.ChangeHandoverSettings(7, 1000, _kit.Admin, DateTime.UtcNow).Error.Code
        );
    }

    private async Task<Guid?> ClaimAsync(DateTime slot, IOrganizerScheduleLock? locks = null) =>
        await _kit.Scheduler(locks)
            .ClaimHostAsync(_kit.Page, _kit.Type, slot, null, null, null, DateTime.UtcNow, default);

    private sealed class RecordingLock : IOrganizerScheduleLock
    {
        public List<Guid> Order { get; } = [];

        public Task AcquireAsync(Guid tenantId, Guid organizerUserId, CancellationToken ct)
        {
            Order.Add(organizerUserId);
            return Task.CompletedTask;
        }
    }
}
