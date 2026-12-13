using BuildingBlocks.Messaging.WalletIntegrationEvents;
using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.Campaigns.Application.Scheduling.Consumers;
using TaxVision.Campaigns.Domain.Scheduling;
using TaxVision.Campaigns.Tests.Fakes;

namespace TaxVision.Campaigns.Tests.Application;

/// <summary>PW-06 (D-39): la campaña pausada por saldo sale sola si la oficina recarga dentro de 7 días.</summary>
public sealed class ResumeSchedulesOnTopUpConsumerTests
{
    private readonly Guid _tenantId = Guid.NewGuid();
    private readonly FakeCampaignScheduleRepository _schedules = new();
    private readonly FakeUnitOfWork _unitOfWork = new();

    [Fact]
    public async Task A_top_up_resumes_the_campaign_to_send_right_away()
    {
        var schedule = Paused(DateTime.UtcNow.AddDays(-2));

        await TopUpAsync("topup");

        Assert.Equal(ScheduleStatus.Active, schedule.Status);
        Assert.Null(schedule.PauseReason);
        Assert.True(schedule.IsClaimable(DateTime.UtcNow));
        Assert.True(schedule.NextFireAtUtc > DateTime.UtcNow.AddMinutes(-1));
    }

    [Fact]
    public async Task After_seven_days_the_office_decides()
    {
        var schedule = Paused(DateTime.UtcNow.AddDays(-8));

        await TopUpAsync("topup");

        Assert.Equal(ScheduleStatus.Paused, schedule.Status);
    }

    [Theory]
    [InlineData("reserve")]
    [InlineData("release")]
    [InlineData("settle")]
    public async Task Spending_does_not_resume_anything(string reason)
    {
        var schedule = Paused(DateTime.UtcNow.AddDays(-1));

        await TopUpAsync(reason);

        Assert.Equal(ScheduleStatus.Paused, schedule.Status);
        Assert.Equal(0, _unitOfWork.SaveChangesCallCount);
    }

    [Fact]
    public async Task Another_pause_or_another_office_is_left_alone()
    {
        var byUser = Schedule(_tenantId);
        byUser.Pause();
        var other = Schedule(Guid.NewGuid());
        other.PauseForInsufficientFunds(DateTime.UtcNow);

        await TopUpAsync("topup");

        Assert.Equal(ScheduleStatus.Paused, byUser.Status);
        Assert.Equal(ScheduleStatus.Paused, other.Status);
    }

    [Fact]
    public void A_recurring_campaign_keeps_its_calendar_after_the_late_send()
    {
        var slot = DateTime.UtcNow.AddDays(-2);
        var schedule = CampaignSchedule
            .CreateRecurring(_tenantId, Guid.NewGuid(), slot, RecurrenceFrequency.Weekly, null, [Guid.NewGuid()])
            .Value;
        schedule.PauseForInsufficientFunds(DateTime.UtcNow.AddDays(-2));
        schedule.ResumeAfterTopUp(DateTime.UtcNow);

        schedule.MarkFired(Guid.NewGuid(), DateTime.UtcNow);

        Assert.Equal(slot.AddDays(7), schedule.NextFireAtUtc);
    }

    [Fact]
    public void Offboarding_whoever_sends_it_stops_the_automatic_resume()
    {
        var schedule = Paused(DateTime.UtcNow.AddDays(-1));

        schedule.PauseOnOffboarding();

        Assert.Equal(SchedulePauseReason.OwnerOffboarded, schedule.PauseReason);
        Assert.True(schedule.ResumeAfterTopUp(DateTime.UtcNow).IsFailure);
    }

    private CampaignSchedule Paused(DateTime pausedAtUtc)
    {
        var schedule = Schedule(_tenantId);
        schedule.PauseForInsufficientFunds(pausedAtUtc);
        return schedule;
    }

    private CampaignSchedule Schedule(Guid tenantId)
    {
        var schedule = CampaignSchedule
            .CreateOneTime(tenantId, Guid.NewGuid(), DateTime.UtcNow.AddDays(-9), [Guid.NewGuid()])
            .Value;
        _schedules.Schedules.Add(schedule);
        return schedule;
    }

    private Task TopUpAsync(string reason) =>
        ResumeSchedulesOnTopUpConsumer.Handle(
            new WalletBalanceChangedIntegrationEvent { TenantId = _tenantId, Reason = reason },
            _schedules,
            _unitOfWork,
            new FakeCorrelationContext(),
            NullLogger<CampaignSchedule>.Instance,
            CancellationToken.None
        );
}
