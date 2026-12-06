using TaxVision.Calendar.Application.PublicBookings.Platform;
using Xunit;

namespace TaxVision.Calendar.Tests.Application;

/// <summary>F10: las horas a las que se puede mover una demo son las que vería el visitante, sin la suya.</summary>
public sealed class RescheduleOptionsTests
{
    private readonly DemoHostKit _kit = new();

    [Fact]
    public async Task Offers_the_free_times_of_the_page_without_the_taken_one()
    {
        _kit.ActivePage(_kit.Ana);
        var slots = await _kit.SlotsAsync();
        var demo = await _kit.ConfirmAsync(_kit.Ana, slots[0]);

        var options = await ListRescheduleOptionsHandler.Handle(
            new ListRescheduleOptionsQuery(DemoHostKit.Tenant, demo.Id),
            _kit.Store,
            _kit.Store,
            _kit.Scheduler(),
            default
        );

        Assert.True(options.IsSuccess, options.IsFailure ? options.Error.Code : null);
        Assert.DoesNotContain(slots[0], options.Value);
        // La media hora siguiente queda en el margen de la demo; una hora después ya está libre.
        Assert.Contains(slots.First(s => s >= slots[0].AddHours(1)), options.Value);
    }

    [Fact]
    public async Task An_unknown_demo_has_no_options()
    {
        _kit.ActivePage(_kit.Ana);

        var options = await ListRescheduleOptionsHandler.Handle(
            new ListRescheduleOptionsQuery(DemoHostKit.Tenant, Guid.NewGuid()),
            _kit.Store,
            _kit.Store,
            _kit.Scheduler(),
            default
        );

        Assert.Equal("Calendar.PublicBooking.NotFound", options.Error.Code);
    }
}
