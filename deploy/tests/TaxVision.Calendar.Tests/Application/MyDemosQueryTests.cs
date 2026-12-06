using TaxVision.Calendar.Application.Platform;
using TaxVision.Calendar.Application.PublicBookings.Platform;
using TaxVision.Calendar.Tests.TestDoubles;
using Xunit;

namespace TaxVision.Calendar.Tests.Application;

/// <summary>V2-F7-L07: «Mis demos» trae solo las del usuario del token; la lista del equipo filtra por anfitrión.</summary>
public sealed class MyDemosQueryTests
{
    private readonly DemoHostKit _kit = new();

    [Fact]
    public async Task Returns_only_own_demos()
    {
        _kit.ActivePage(_kit.Ana, _kit.Ben);
        var slots = await _kit.SlotsAsync();
        var mine = await _kit.ConfirmAsync(_kit.Ana, slots[0]);
        await _kit.ConfirmAsync(_kit.Ben, slots[0]);
        _kit.Bus.Published.Clear();
        var now = DateTime.UtcNow;

        var result = await ListMyDemosHandler.Handle(
            new ListMyDemosQuery(DemoHostKit.Tenant, _kit.Ana, now, now.AddDays(30), Operator: OperatorStamps.Operator),
            _kit.Store,
            _kit.Store,
            _kit.UnitOfWork,
            _kit.Bus,
            default
        );

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Code : null);
        var item = Assert.Single(result.Value.Items);
        Assert.Equal((mine.Id, _kit.Ana), (item.Id, item.HostUserId));
        Assert.Equal(CalendarOperatorAudit.MyDemosViewed, OperatorStamps.SingleAudit(_kit.Bus.Published).Action);
    }

    [Fact]
    public async Task The_host_sees_the_meeting_link_but_not_how_to_contact_the_prospect()
    {
        _kit.ActivePage(_kit.Ana, _kit.Ben);
        var slots = await _kit.SlotsAsync();
        await _kit.ConfirmAsync(_kit.Ana, slots[0]);
        var now = DateTime.UtcNow;

        var result = await ListMyDemosHandler.Handle(
            new ListMyDemosQuery(DemoHostKit.Tenant, _kit.Ana, now, now.AddDays(30), Operator: OperatorStamps.Operator),
            _kit.Store,
            _kit.Store,
            _kit.UnitOfWork,
            _kit.Bus,
            default
        );

        var item = Assert.Single(result.Value.Items);
        Assert.False(string.IsNullOrEmpty(item.Name));
        Assert.Null(item.Email);
        Assert.Null(item.Phone);
        Assert.Equal("https://zoom.us/j/1", item.MeetingUrl);
    }

    [Fact]
    public async Task The_team_list_filters_by_host()
    {
        var page = _kit.ActivePage(_kit.Ana, _kit.Ben);
        var slots = await _kit.SlotsAsync();
        await _kit.ConfirmAsync(_kit.Ana, slots[0]);
        var bens = await _kit.ConfirmAsync(_kit.Ben, slots[0]);
        var now = DateTime.UtcNow;

        var result = await ListPublicBookingsHandler.Handle(
            new ListPublicBookingsQuery(
                DemoHostKit.Tenant,
                page.Id,
                now,
                now.AddDays(30),
                null,
                null,
                null,
                Operator: OperatorStamps.Operator,
                HostUserId: _kit.Ben
            ),
            _kit.Store,
            _kit.Store,
            _kit.UnitOfWork,
            _kit.Bus,
            default
        );

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Code : null);
        Assert.Equal(bens.Id, Assert.Single(result.Value.Items).Id);
    }
}
