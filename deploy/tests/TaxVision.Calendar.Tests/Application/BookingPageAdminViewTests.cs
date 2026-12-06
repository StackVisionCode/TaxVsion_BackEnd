using TaxVision.Calendar.Application.PublicBookings.Platform;
using TaxVision.Calendar.Domain.PublicBookings;
using TaxVision.Calendar.Tests.TestDoubles;
using Xunit;

namespace TaxVision.Calendar.Tests.Application;

/// <summary>La consola ve si la página se apagó por pausar al último anfitrión (se reenciende al reanudar).</summary>
public sealed class BookingPageAdminViewTests
{
    private readonly DemoHostKit _kit = new();

    [Fact]
    public async Task The_view_says_when_pausing_the_last_host_switched_the_page_off()
    {
        var page = _kit.ActivePage(_kit.Ana);

        var paused = await PauseBookingPageHostHandler.Handle(
            new PauseBookingPageHostCommand(
                DemoHostKit.Tenant,
                _kit.Admin,
                page.Id,
                _kit.Ana,
                DemoHostKit.Reason,
                DateTime.UtcNow.AddDays(7),
                HostUpcomingPolicy.Keep,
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
        Assert.False(paused.Value.Page.IsActive);
        Assert.True(paused.Value.Page.SwitchedOffByHostPause);
    }
}
