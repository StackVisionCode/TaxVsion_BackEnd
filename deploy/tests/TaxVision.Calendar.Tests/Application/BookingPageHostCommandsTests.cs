using BuildingBlocks.Messaging.CalendarIntegrationEvents;
using TaxVision.Calendar.Application.Platform;
using TaxVision.Calendar.Application.PublicBookings.DomainEvents;
using TaxVision.Calendar.Application.PublicBookings.Platform;
using TaxVision.Calendar.Domain.PublicBookings;
using TaxVision.Calendar.Domain.PublicBookings.Events;
using TaxVision.Calendar.Tests.Domain;
using TaxVision.Calendar.Tests.TestDoubles;
using Wolverine;
using Xunit;

namespace TaxVision.Calendar.Tests.Application;

/// <summary>V2-F7-L01: agregar, editar y quitar anfitriones con versión, motivo y auditoría; evento sin PII.</summary>
public sealed class BookingPageHostCommandsTests
{
    private readonly DemoHostKit _kit = new();

    [Fact]
    public async Task Adding_a_host_saves_it_and_records_ids_only()
    {
        var page = _kit.ActivePage(_kit.Ana);

        var added = await AddBookingPageHostHandler.Handle(
            new AddBookingPageHostCommand(
                DemoHostKit.Tenant,
                _kit.Admin,
                page.Id,
                BookingPageTests.Host(_kit.Ben, order: 1),
                DemoHostKit.Reason,
                page.Version,
                OperatorStamps.Operator
            ),
            _kit.Store,
            _kit.UnitOfWork,
            _kit.Bus,
            default
        );

        Assert.True(added.IsSuccess, added.IsFailure ? added.Error.Code : null);
        Assert.NotNull(page.FindActiveHost(_kit.Ben));
        var audit = OperatorStamps.SingleAudit(_kit.Bus.Published);
        Assert.Equal(CalendarOperatorAudit.BookingPageHostAdded, audit.Action);
        Assert.Contains(_kit.Ben.ToString(), audit.AfterJson);
        Assert.DoesNotContain("@taxoffix.io", audit.AfterJson);
        Assert.Equal(DemoHostKit.Reason, audit.Reason);
    }

    [Fact]
    public async Task Removing_a_host_hands_over_their_future_demos_on_that_page()
    {
        var page = _kit.ActivePage(_kit.Ana, _kit.Ben);
        var booking = await _kit.ConfirmAsync(_kit.Ana, (await _kit.SlotsAsync())[0]);
        _kit.Bus.Published.Clear();

        var removed = await RemoveBookingPageHostHandler.Handle(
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

        Assert.True(removed.IsSuccess, removed.IsFailure ? removed.Error.Code : null);
        Assert.DoesNotContain(page.Hosts, h => h.UserId == _kit.Ana);
        Assert.Equal(_kit.Ben, booking.HostUserId);
        Assert.Equal(1, removed.Value.Moved);
        Assert.Single(_kit.Bus.Published.OfType<PublicBookingRescheduledIntegrationEvent>());
        Assert.Equal(
            CalendarOperatorAudit.BookingPageHostRemoved,
            OperatorStamps.SingleAudit(_kit.Bus.Published).Action
        );
    }

    // V2-F7-L04: pausar con «conservar» deja sus demos; con «traspasar» (por defecto) las reparte como al quitar.
    [Theory]
    [InlineData(HostUpcomingPolicy.Keep, 0, 1)]
    [InlineData(HostUpcomingPolicy.Handover, 1, 0)]
    public async Task Pausing_a_host_keeps_or_hands_over_their_demos(HostUpcomingPolicy policy, int moved, int kept)
    {
        var page = _kit.ActivePage(_kit.Ana, _kit.Ben);
        var booking = await _kit.ConfirmAsync(_kit.Ana, (await _kit.SlotsAsync())[0]);
        _kit.Bus.Published.Clear();

        var paused = await PauseBookingPageHostHandler.Handle(
            new PauseBookingPageHostCommand(
                DemoHostKit.Tenant,
                _kit.Admin,
                page.Id,
                _kit.Ana,
                DemoHostKit.Reason,
                DateTime.UtcNow.AddDays(7),
                policy,
                page.Version,
                OperatorStamps.Operator
            ),
            _kit.Store,
            _kit.Handover(),
            _kit.UnitOfWork,
            _kit.Bus,
            default
        );

        Assert.True(paused.IsSuccess, paused.IsFailure ? paused.Error.Code : null);
        Assert.Equal((moved, 0, kept), (paused.Value.Moved, paused.Value.NeedsReschedule, paused.Value.Kept));
        Assert.Equal(policy == HostUpcomingPolicy.Keep ? _kit.Ana : _kit.Ben, booking.HostUserId);
        Assert.True(page.Hosts.Single(h => h.UserId == _kit.Ana).IsPaused);
        Assert.Equal(
            CalendarOperatorAudit.BookingPageHostPaused,
            OperatorStamps.SingleAudit(_kit.Bus.Published).Action
        );
    }

    [Fact]
    public async Task Resuming_a_host_is_audited()
    {
        var page = _kit.ActivePage(_kit.Ana, _kit.Ben);
        page.PauseHost(
            _kit.Ana,
            DemoHostKit.Reason,
            null,
            HostUpcomingPolicy.Keep,
            page.Version,
            _kit.Admin,
            DateTime.UtcNow
        );

        var resumed = await ResumeBookingPageHostHandler.Handle(
            new ResumeBookingPageHostCommand(
                DemoHostKit.Tenant,
                _kit.Admin,
                page.Id,
                _kit.Ana,
                DemoHostKit.Reason,
                page.Version,
                OperatorStamps.Operator
            ),
            _kit.Store,
            _kit.UnitOfWork,
            _kit.Bus,
            default
        );

        Assert.True(resumed.IsSuccess, resumed.IsFailure ? resumed.Error.Code : null);
        Assert.NotNull(page.FindActiveHost(_kit.Ana));
        Assert.Equal(
            CalendarOperatorAudit.BookingPageHostResumed,
            OperatorStamps.SingleAudit(_kit.Bus.Published).Action
        );
    }

    [Fact]
    public async Task A_stale_version_changes_nothing()
    {
        var page = _kit.ActivePage(_kit.Ana);

        var removed = await RemoveBookingPageHostHandler.Handle(
            new RemoveBookingPageHostCommand(
                DemoHostKit.Tenant,
                _kit.Admin,
                page.Id,
                _kit.Ana,
                DemoHostKit.Reason,
                HostUpcomingPolicy.Handover,
                page.Version + 1
            ),
            _kit.Store,
            _kit.Handover(),
            _kit.UnitOfWork,
            _kit.Bus,
            default
        );

        Assert.Equal("Calendar.BookingPage.StaleVersion", removed.Error.Code);
        Assert.NotNull(page.FindActiveHost(_kit.Ana));
        Assert.Equal(0, _kit.UnitOfWork.Saves);
    }

    [Fact]
    public async Task Host_changed_event_has_no_personal_data()
    {
        var page = _kit.ActivePage(_kit.Ana);

        var evt = await BookingPageHostChangedDomainEventHandler.Handle(
            new BookingPageHostChangedDomainEvent(
                page.Id,
                DemoHostKit.Tenant,
                _kit.Ana,
                BookingPageHostChange.Removed,
                DateTime.UtcNow
            ),
            _kit.Store,
            new Envelope { CorrelationId = "trace-1" },
            default
        );

        Assert.Equal(
            (page.Id, _kit.Ana, "Removed", "trace-1"),
            (evt.BookingPageId, evt.UserId, evt.Change, evt.CorrelationId)
        );
        Assert.Equal(
            ["BookingPageId", "UserId", "Change", "Version"],
            typeof(BookingPageHostChangedIntegrationEvent)
                .GetProperties()
                .Where(p => p.DeclaringType == typeof(BookingPageHostChangedIntegrationEvent))
                .Select(p => p.Name)
        );
    }
}
