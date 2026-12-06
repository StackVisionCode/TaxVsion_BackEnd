using TaxVision.Calendar.Application.Availability;
using TaxVision.Calendar.Application.Platform;
using TaxVision.Calendar.Application.PublicBookings.Platform;
using TaxVision.Calendar.Tests.TestDoubles;
using Xunit;

namespace TaxVision.Calendar.Tests.Application;

/// <summary>V2-F7-L06: el horario de un anfitrión se lee y se cambia desde su página; solo si es anfitrión de ella.</summary>
public sealed class HostAvailabilityTests
{
    private static readonly IReadOnlyList<AvailabilityRuleInput> Weekdays =
    [
        new(62, new TimeOnly(10, 0), new TimeOnly(16, 0), "America/Chicago"),
    ];

    private readonly DemoHostKit _kit = new();

    [Fact]
    public async Task Rejects_non_host_user()
    {
        var page = _kit.ActivePage(_kit.Ana);

        var read = await GetBookingPageHostAvailabilityHandler.Handle(
            new GetBookingPageHostAvailabilityQuery(DemoHostKit.Tenant, page.Id, _kit.Cy),
            _kit.Store,
            _kit.Availability,
            default
        );
        var write = await ChangeAsync(page.Id, _kit.Cy);

        Assert.Equal("Calendar.BookingPage.HostNotOnPage", read.Error.Code);
        Assert.Equal("Calendar.BookingPage.HostNotOnPage", write.Error.Code);
        Assert.Equal(0, _kit.UnitOfWork.Saves);
        Assert.Empty(_kit.Bus.Published);
    }

    [Fact]
    public async Task A_host_schedule_is_replaced_with_reason_and_audit()
    {
        var page = _kit.ActivePage(_kit.Ana);

        Assert.Equal(
            "Calendar.BookingPage.ReasonInvalid",
            (await ChangeAsync(page.Id, _kit.Ana, reason: null)).Error.Code
        );
        var changed = await ChangeAsync(page.Id, _kit.Ana);

        Assert.True(changed.IsSuccess, changed.IsFailure ? changed.Error.Code : null);
        var rule = Assert.Single(changed.Value);
        Assert.Equal((_kit.Ana, 62, "America/Chicago"), (rule.UserId, rule.DaysMask, rule.TimeZoneId));
        var audit = OperatorStamps.SingleAudit(_kit.Bus.Published);
        Assert.Equal(CalendarOperatorAudit.BookingPageHostAvailabilityChanged, audit.Action);
        Assert.Contains("\"daysMask\":62", audit.AfterJson);
    }

    private Task<BuildingBlocks.Results.Result<IReadOnlyList<AvailabilityRuleResponse>>> ChangeAsync(
        Guid pageId,
        Guid host,
        string? reason = DemoHostKit.Reason
    ) =>
        ChangeBookingPageHostAvailabilityHandler.Handle(
            new ChangeBookingPageHostAvailabilityCommand(
                DemoHostKit.Tenant,
                _kit.Admin,
                pageId,
                host,
                Weekdays,
                reason,
                OperatorStamps.Operator
            ),
            _kit.Store,
            _kit.Availability,
            _kit.UnitOfWork,
            _kit.Bus,
            default
        );
}
