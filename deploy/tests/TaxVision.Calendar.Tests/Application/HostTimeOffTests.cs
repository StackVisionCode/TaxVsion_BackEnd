using BuildingBlocks.Results;
using TaxVision.Calendar.Application.Platform;
using TaxVision.Calendar.Application.PublicBookings.Platform;
using TaxVision.Calendar.Tests.TestDoubles;
using Xunit;

namespace TaxVision.Calendar.Tests.Application;

/// <summary>F10: el tiempo libre del anfitrión cierra sus horarios, avisa de las demos que caen dentro y se audita.</summary>
public sealed class HostTimeOffTests
{
    private readonly DemoHostKit _kit = new();

    [Fact]
    public async Task Time_off_closes_the_host_slots_and_is_audited()
    {
        _kit.ActivePage(_kit.Ana);
        var slots = await _kit.SlotsAsync();
        var first = slots[0];

        var added = await AddAsync(_kit.Ana, first.AddMinutes(-1), first.AddHours(2));

        Assert.True(added.IsSuccess, added.IsFailure ? added.Error.Code : null);
        Assert.Equal(DemoHostKit.Reason, added.Value.Reason);
        Assert.Equal(0, added.Value.DemosInside);
        Assert.DoesNotContain(first, await _kit.SlotsAsync());
        var audit = OperatorStamps.SingleAudit(_kit.Bus.Published);
        Assert.Equal(CalendarOperatorAudit.BookingPageHostTimeOffAdded, audit.Action);
        Assert.Equal(DemoHostKit.Reason, audit.Reason);
        Assert.Equal(1, _kit.UnitOfWork.Saves);
    }

    [Fact]
    public async Task Confirmed_demos_inside_the_time_off_are_counted()
    {
        _kit.ActivePage(_kit.Ana);
        var slots = await _kit.SlotsAsync();
        await _kit.ConfirmAsync(_kit.Ana, slots[0]);

        var added = await AddAsync(_kit.Ana, slots[0].AddMinutes(-30), slots[0].AddHours(3));
        var listed = await ListBookingPageHostTimeOffHandler.Handle(
            new ListBookingPageHostTimeOffQuery(DemoHostKit.Tenant, _kit.Page.Id, _kit.Ana),
            _kit.Store,
            _kit.Availability,
            _kit.Store,
            default
        );

        Assert.Equal(1, added.Value.DemosInside);
        var item = Assert.Single(listed.Value);
        Assert.Equal((added.Value.Id, 1), (item.Id, item.DemosInside));
    }

    [Theory]
    [InlineData("HostNotOnPage", 0, 2, DemoHostKit.Reason)]
    [InlineData("ReasonInvalid", 0, 2, "short")]
    [InlineData("TimeOffInvalid", 2, 1, DemoHostKit.Reason)]
    [InlineData("TimeOffInvalid", 0, 24 * 91, DemoHostKit.Reason)]
    [InlineData("TimeOffInvalid", -48, -24, DemoHostKit.Reason)]
    public async Task Rejects_bad_time_off(string code, int startHours, int endHours, string reason)
    {
        _kit.ActivePage(_kit.Ana);
        var host = code == "HostNotOnPage" ? _kit.Cy : _kit.Ana;
        var now = DateTime.UtcNow;

        var added = await AddAsync(host, now.AddHours(startHours), now.AddHours(endHours), reason);

        Assert.EndsWith(code, added.Error.Code);
        Assert.Equal(0, _kit.UnitOfWork.Saves);
        Assert.Empty(_kit.Bus.Published);
    }

    [Fact]
    public async Task Removing_time_off_reopens_the_slots_and_only_for_that_host()
    {
        _kit.ActivePage(_kit.Ana, _kit.Ben);
        var slots = await _kit.SlotsAsync();
        var added = await AddAsync(_kit.Ana, slots[0].AddMinutes(-1), slots[0].AddHours(2));
        _kit.Bus.Published.Clear();

        var wrongHost = await RemoveAsync(_kit.Ben, added.Value.Id);
        var removed = await RemoveAsync(_kit.Ana, added.Value.Id);

        Assert.Equal("Calendar.BookingPage.TimeOffNotFound", wrongHost.Error.Code);
        Assert.True(removed.IsSuccess, removed.IsFailure ? removed.Error.Code : null);
        Assert.Empty(await _kit.Availability.ListAllBlocksForUserAsync(DemoHostKit.Tenant, _kit.Ana));
        Assert.Equal(
            CalendarOperatorAudit.BookingPageHostTimeOffRemoved,
            OperatorStamps.SingleAudit(_kit.Bus.Published).Action
        );
    }

    private Task<Result<HostTimeOffView>> AddAsync(
        Guid host,
        DateTime startUtc,
        DateTime endUtc,
        string reason = DemoHostKit.Reason
    ) =>
        AddBookingPageHostTimeOffHandler.Handle(
            new AddBookingPageHostTimeOffCommand(
                DemoHostKit.Tenant,
                _kit.Admin,
                _kit.Page.Id,
                host,
                startUtc,
                endUtc,
                reason,
                OperatorStamps.Operator
            ),
            _kit.Store,
            _kit.Availability,
            _kit.Store,
            _kit.UnitOfWork,
            _kit.Bus,
            default
        );

    private Task<Result> RemoveAsync(Guid host, Guid timeOffId) =>
        RemoveBookingPageHostTimeOffHandler.Handle(
            new RemoveBookingPageHostTimeOffCommand(
                DemoHostKit.Tenant,
                _kit.Admin,
                _kit.Page.Id,
                host,
                timeOffId,
                DemoHostKit.Reason,
                OperatorStamps.Operator
            ),
            _kit.Store,
            _kit.Availability,
            _kit.UnitOfWork,
            _kit.Bus,
            default
        );
}
