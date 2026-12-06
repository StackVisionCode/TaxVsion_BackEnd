using TaxVision.Calendar.Application.PublicBookings.Platform;
using TaxVision.Calendar.Domain.PublicBookings;
using TaxVision.Calendar.Tests.TestDoubles;
using Xunit;

namespace TaxVision.Calendar.Tests.Application;

/// <summary>
/// A quién se puede pasar una demo: los anfitriones de la página libres a esa hora, sin el actual ni los pausados.
/// Es la misma regla que valida la reasignación, así que todo candidato se acepta.
/// </summary>
public sealed class ReassignCandidatesTests
{
    private readonly DemoHostKit _kit = new();

    [Fact]
    public async Task Only_free_active_hosts_other_than_the_current_one()
    {
        _kit.ActivePage(_kit.Ana, _kit.Ben, _kit.Cy);
        var slots = await _kit.SlotsAsync();
        var booking = await _kit.ConfirmAsync(_kit.Ana, slots[0]);
        await _kit.ConfirmAsync(_kit.Ben, slots[0]);

        var candidates = await CandidatesAsync(booking.Id);

        Assert.True(candidates.IsSuccess, candidates.IsFailure ? candidates.Error.Code : null);
        var cy = Assert.Single(candidates.Value);
        Assert.Equal(_kit.Cy, cy.UserId);
        Assert.False(string.IsNullOrWhiteSpace(cy.DisplayName));
        var reassigned = await ReassignPublicBookingHandler.Handle(
            new ReassignPublicBookingCommand(
                DemoHostKit.Tenant,
                _kit.Admin,
                booking.Id,
                cy.UserId,
                DemoHostKit.Reason,
                OperatorStamps.Operator
            ),
            _kit.Store,
            _kit.Store,
            _kit.Appointments,
            _kit.Scheduler(),
            _kit.Notices(),
            _kit.UnitOfWork,
            _kit.Bus,
            default
        );
        Assert.True(reassigned.IsSuccess, reassigned.IsFailure ? reassigned.Error.Code : null);
    }

    [Fact]
    public async Task Paused_hosts_are_not_candidates()
    {
        var page = _kit.ActivePage(_kit.Ana, _kit.Ben, _kit.Cy);
        var booking = await _kit.ConfirmAsync(_kit.Ana, (await _kit.SlotsAsync())[0]);
        Assert.True(
            page.PauseHost(
                _kit.Cy,
                DemoHostKit.Reason,
                null,
                HostUpcomingPolicy.Keep,
                page.Version,
                _kit.Admin,
                DateTime.UtcNow
            ).IsSuccess
        );

        var candidates = await CandidatesAsync(booking.Id);

        Assert.Equal([_kit.Ben], candidates.Value.Select(c => c.UserId));
        Assert.Equal("Calendar.PublicBooking.NotFound", (await CandidatesAsync(Guid.NewGuid())).Error.Code);
    }

    private Task<BuildingBlocks.Results.Result<IReadOnlyList<ReassignCandidateView>>> CandidatesAsync(Guid bookingId) =>
        ListReassignCandidatesHandler.Handle(
            new ListReassignCandidatesQuery(DemoHostKit.Tenant, bookingId),
            _kit.Store,
            _kit.Store,
            _kit.Scheduler(),
            default
        );
}
