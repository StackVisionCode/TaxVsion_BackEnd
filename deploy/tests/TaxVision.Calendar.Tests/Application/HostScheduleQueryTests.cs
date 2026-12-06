using System.Text.Json;
using TaxVision.Calendar.Application.PublicBookings.Platform;
using Xunit;

namespace TaxVision.Calendar.Tests.Application;

/// <summary>V2-F7-L06: el horario efectivo de los anfitriones (libre y ocupado) sin ningún dato del visitante.</summary>
public sealed class HostScheduleQueryTests
{
    private readonly DemoHostKit _kit = new();

    [Fact]
    public async Task Has_no_visitor_fields()
    {
        var page = _kit.ActivePage(_kit.Ana, _kit.Ben);
        var slots = await _kit.SlotsAsync();
        await _kit.ConfirmAsync(_kit.Ana, slots[0], "jane@acme-tax.com");
        var now = DateTime.UtcNow;

        var schedule = await GetBookingPageHostScheduleHandler.Handle(
            new GetBookingPageHostScheduleQuery(DemoHostKit.Tenant, page.Id, now, now.AddDays(7)),
            _kit.Store,
            _kit.Appointments,
            _kit.Availability,
            _kit.Scheduler(),
            default
        );

        Assert.True(schedule.IsSuccess, schedule.IsFailure ? schedule.Error.Code : null);
        var ana = schedule.Value.Hosts.Single(h => h.UserId == _kit.Ana);
        var demo = Assert.Single(ana.Busy);
        Assert.Equal(("Demo", slots[0]), (demo.Kind, demo.StartUtc));
        Assert.DoesNotContain(slots[0], ana.FreeStarts);
        Assert.Contains(slots[0], schedule.Value.Hosts.Single(h => h.UserId == _kit.Ben).FreeStarts);

        var json = JsonSerializer.Serialize(schedule.Value);
        Assert.DoesNotContain("acme-tax", json);
        Assert.DoesNotContain("Jane", json);
        Assert.DoesNotContain("Email", json);
        Assert.DoesNotContain("Company", json);
    }

    [Fact]
    public async Task The_range_is_limited()
    {
        var page = _kit.ActivePage(_kit.Ana);
        var now = DateTime.UtcNow;

        var tooLong = await GetBookingPageHostScheduleHandler.Handle(
            new GetBookingPageHostScheduleQuery(DemoHostKit.Tenant, page.Id, now, now.AddDays(40)),
            _kit.Store,
            _kit.Appointments,
            _kit.Availability,
            _kit.Scheduler(),
            default
        );

        Assert.Equal("Calendar.PublicBooking.RangeInvalid", tooLong.Error.Code);
    }
}
