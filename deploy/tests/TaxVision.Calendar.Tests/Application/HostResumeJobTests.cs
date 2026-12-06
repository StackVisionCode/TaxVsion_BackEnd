using BuildingBlocks.Messaging.CalendarIntegrationEvents;
using TaxVision.Calendar.Application.PublicBookings;
using TaxVision.Calendar.Domain.PublicBookings;
using Xunit;

namespace TaxVision.Calendar.Tests.Application;

/// <summary>V2-F7-L04: el job devuelve al anfitrión pausado en su fecha de regreso, una página por unidad.</summary>
public sealed class HostResumeJobTests
{
    private readonly DemoHostKit _kit = new();

    [Fact]
    public async Task Resumes_on_date()
    {
        var page = _kit.ActivePage(_kit.Ana, _kit.Ben);
        var back = DateTime.UtcNow.AddDays(3);
        Assert.True(
            page.PauseHost(
                _kit.Ana,
                DemoHostKit.Reason,
                back,
                HostUpcomingPolicy.Keep,
                page.Version,
                _kit.Admin,
                DateTime.UtcNow
            ).IsSuccess
        );
        page.ClearDomainEvents();
        var target = new BookingPageRef(DemoHostKit.Tenant, page.Id);

        var early = await BookingPageMaintenance.ResumeDueHostsAsync(target, _kit.Store, back.AddMinutes(-1), default);
        Assert.Null(early);
        Assert.Null(page.FindActiveHost(_kit.Ana));
        Assert.Empty(await _kit.Store.ListPagesWithDueResumesAsync(back.AddMinutes(-1), 10));

        Assert.Single(await _kit.Store.ListPagesWithDueResumesAsync(back, 10));
        var resumed = await BookingPageMaintenance.ResumeDueHostsAsync(target, _kit.Store, back, default);
        Assert.Same(page, resumed);
        // El job guarda y después arma los avisos con la versión ya guardada.
        var events = BookingPageMaintenance.DrainHostEvents(resumed, "trace");

        Assert.NotNull(page.FindActiveHost(_kit.Ana));
        var evt = Assert.Single(events);
        Assert.Equal((_kit.Ana, "Resumed", "trace"), (evt.UserId, evt.Change, evt.CorrelationId));
        Assert.IsType<BookingPageHostChangedIntegrationEvent>(evt);
        Assert.Empty(page.DomainEvents);
        Assert.Empty(await _kit.Store.ListPagesWithDueResumesAsync(back, 10));
    }
}
