using TaxVision.Campaigns.Application.FreeChannels;
using TaxVision.Campaigns.Domain.FreeChannels;
using TaxVision.Campaigns.Tests.Fakes;

namespace TaxVision.Campaigns.Tests.Application;

/// <summary>PlatformAdmin consulta y cambia la política de Push e In-App sin redesplegar; cada cambio con motivo.</summary>
public sealed class ChangeFreeChannelPolicyHandlerTests
{
    private static readonly Guid Admin = Guid.NewGuid();
    private readonly FakeFreeChannelPolicyRepository _policies = new();
    private readonly FakeUnitOfWork _unitOfWork = new();
    private readonly FixedClock _clock = new(TestFreeChannelGuard.Noon);

    private Task<BuildingBlocks.Results.Result<FreeChannelPolicyResponse>> ChangeAsync(
        ChangeFreeChannelPolicyCommand command
    ) =>
        ChangeFreeChannelPolicyHandler.Handle(
            command,
            _policies,
            _unitOfWork,
            new FakeMessageBus(),
            _clock,
            CancellationToken.None
        );

    [Fact]
    public async Task Without_a_stored_policy_the_query_returns_the_approved_defaults()
    {
        var policy = await GetFreeChannelPolicyHandler.Handle(
            new GetFreeChannelPolicyQuery(),
            _policies,
            CancellationToken.None
        );

        Assert.Equal(
            ("Measure", 1, 3, 2, 7),
            (policy.Mode, policy.PushPerDay, policy.PushPerSevenDays, policy.InAppPerDay, policy.InAppPerSevenDays)
        );
        Assert.Equal(
            ("21:00", "08:00", 24, 30),
            (policy.QuietHoursStart, policy.QuietHoursEnd, policy.MinimumRecurrenceHours, policy.DeviceFreshnessDays)
        );
        Assert.Equal(FreeChannelEntitlementKeys.PlatformMaxConcurrentRuns, policy.MaxConcurrentRuns);
        Assert.Null(policy.UpdatedAtUtc);
    }

    [Fact]
    public async Task The_first_change_seeds_the_default_and_records_one_entry_per_setting()
    {
        var result = await ChangeAsync(
            new ChangeFreeChannelPolicyCommand(
                "Turn the limits on",
                Admin,
                Mode: FreeChannelsMode.Enforce,
                PushPerDay: 2,
                PushPerSevenDays: 5,
                QuietHoursStart: new TimeOnly(22, 0)
            )
        );

        Assert.True(result.IsSuccess);
        Assert.Equal(
            ("Enforce", 2, 5, "22:00", "08:00"),
            (
                result.Value.Mode,
                result.Value.PushPerDay,
                result.Value.PushPerSevenDays,
                result.Value.QuietHoursStart,
                result.Value.QuietHoursEnd
            )
        );
        var stored = Assert.Single(_policies.Policies);
        Assert.Equal(["Mode", "PushFrequencyCap", "PushQuietHours"], stored.Changes.Select(c => c.Setting).Order());
        Assert.Equal(1, _unitOfWork.SaveChangesCallCount);
    }

    [Fact]
    public async Task An_out_of_range_value_changes_nothing()
    {
        var result = await ChangeAsync(
            new ChangeFreeChannelPolicyCommand("Too many", Admin, Mode: FreeChannelsMode.Enforce, InAppPerDay: 0)
        );

        Assert.Equal(FreeChannelPolicyErrors.FrequencyCapOutOfRange, result.Error);
        Assert.Empty(_policies.Policies);
        Assert.Equal(0, _unitOfWork.SaveChangesCallCount);
    }

    [Fact]
    public async Task A_change_without_reason_is_rejected_before_touching_the_policy()
    {
        var result = await ChangeAsync(new ChangeFreeChannelPolicyCommand(null, Admin, DeviceFreshnessDays: 45));

        Assert.Equal(FreeChannelPolicyErrors.ReasonRequired, result.Error);
        Assert.Empty(_policies.Policies);
    }

    [Fact]
    public async Task Sending_the_current_values_is_a_no_change()
    {
        var result = await ChangeAsync(
            new ChangeFreeChannelPolicyCommand(
                "Same",
                Admin,
                PushPerDay: 1,
                PushPerSevenDays: 3,
                MinimumRecurrenceHours: 24
            )
        );

        Assert.Equal(FreeChannelPolicyErrors.NoChange, result.Error);
        Assert.Empty(_policies.Policies);
    }

    [Fact]
    public async Task The_history_lists_the_changes_newest_first()
    {
        await ChangeAsync(new ChangeFreeChannelPolicyCommand("First", Admin, DeviceFreshnessDays: 45));
        _clock.UtcNow = _clock.UtcNow.AddHours(1);
        await ChangeAsync(new ChangeFreeChannelPolicyCommand("Second", Admin, DeviceFreshnessDays: 60));

        var history = await ListFreeChannelPolicyChangesHandler.Handle(
            new ListFreeChannelPolicyChangesQuery(50),
            _policies,
            CancellationToken.None
        );

        Assert.Equal(["Second", "First"], history.Select(h => h.Reason));
        Assert.Equal(("45 days", "60 days"), (history[0].Before, history[0].After));
    }

    [Fact]
    public async Task The_channel_switches_start_on_and_change_with_a_reason()
    {
        var before = await GetFreeChannelPolicyHandler.Handle(
            new GetFreeChannelPolicyQuery(),
            _policies,
            CancellationToken.None
        );

        var result = await ChangeAsync(
            new ChangeFreeChannelPolicyCommand("Pause push", Admin, PushEnabled: false, InAppEnabled: true)
        );

        Assert.Equal((true, true), (before.PushEnabled, before.InAppEnabled));
        Assert.True(result.IsSuccess);
        Assert.Equal((false, true), (result.Value.PushEnabled, result.Value.InAppEnabled));
        Assert.Equal("PushChannel", Assert.Single(Assert.Single(_policies.Policies).Changes).Setting);
    }

    [Fact]
    public void Only_platform_admins_reach_the_policy_endpoint()
    {
        var declared = typeof(TaxVision.Campaigns.Api.Controllers.FreeChannelPolicyAdminController).GetCustomAttributes(
            typeof(BuildingBlocks.Web.ActorTypeAuthorization.AllowActorTypesAttribute),
            inherit: true
        );

        var allowed = Assert.Single(
            declared.Cast<BuildingBlocks.Web.ActorTypeAuthorization.AllowActorTypesAttribute>()
        );
        Assert.Equal([BuildingBlocks.ActorTypeAuthorization.ActorType.PlatformAdmin], allowed.ActorTypes);
    }
}
