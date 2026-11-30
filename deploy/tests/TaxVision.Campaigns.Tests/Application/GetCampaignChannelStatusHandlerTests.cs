using Microsoft.Extensions.Options;
using TaxVision.Campaigns.Application.Campaigns.Channels;
using TaxVision.Campaigns.Application.ChannelControl;
using TaxVision.Campaigns.Application.ChannelControl.Queries;
using TaxVision.Campaigns.Domain.Campaigns;
using TaxVision.Campaigns.Domain.ChannelControl;
using TaxVision.Campaigns.Domain.FreeChannels;
using TaxVision.Campaigns.Tests.Fakes;

namespace TaxVision.Campaigns.Tests.Application;

/// <summary>
/// Tarjeta del canal en el CRM: disponible o apagado, estado del control con el motivo que ve la oficina, fin de la
/// restricción temporal y si los límites se miden o se aplican. Sin cuotas.
/// </summary>
public sealed class GetCampaignChannelStatusHandlerTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly DateTime Now = TestFreeChannelGuard.Noon;
    private readonly FakeCampaignChannelControlRepository _controls = new();
    private readonly InMemoryQuotaLedger _ledger = new();
    private static readonly string Period = BuildingBlocks.Quotas.UsagePeriod.MonthOf(Now, null, (string?)null).Key;

    /// <summary>PB2: cada canal trae lo usado (con lo reservado), el límite del mes y cuándo se reinicia.</summary>
    [Fact]
    public async Task Each_channel_shows_its_monthly_quota_and_reset()
    {
        _ledger.Seed(Tenant, FreeChannelEntitlementKeys.PushRecipientsPerPeriod, Period, 85_000);

        var status = await HandleAsync();

        var push = Item(status, "Push");
        Assert.Equal(("ApproachingLimit", 85_000L, 100_000L), (push.State, push.Used, push.Limit));
        Assert.Equal(new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc), push.PeriodEndUtc);
        Assert.Null(push.ReasonCode);
        var inApp = Item(status, "InApp");
        Assert.Equal(("Available", 0L, 100_000L), (inApp.State, inApp.Used, inApp.Limit));
    }

    [Fact]
    public async Task A_used_up_quota_reads_as_limit_reached_but_a_restriction_wins()
    {
        _ledger.Seed(Tenant, FreeChannelEntitlementKeys.PushRecipientsPerPeriod, Period, 100_000);
        _ledger.Seed(Tenant, FreeChannelEntitlementKeys.InAppRecipientsPerPeriod, Period, 100_000);
        Control(CampaignChannel.InApp)
            .Throttle(ChannelControlReason.InvalidTokens, Now.AddHours(24), ChannelControlActor.System, Now);

        var status = await HandleAsync();

        Assert.Equal("LimitReached", Item(status, "Push").State);
        Assert.Equal("TemporarilyThrottled", Item(status, "InApp").State);
    }

    [Fact]
    public async Task A_temporary_restriction_shows_its_reason_and_end()
    {
        var until = Now.AddHours(24);
        var control = Control(CampaignChannel.Push);
        control.Throttle(ChannelControlReason.InvalidTokens, until, ChannelControlActor.System, Now);

        var push = Item(await HandleAsync(), "Push");

        Assert.Equal(
            ("TemporarilyThrottled", "invalid_tokens", until, true),
            (push.State, push.ReasonCode, push.BlockedUntilUtc, push.Available)
        );
    }

    [Fact]
    public async Task An_administrative_disable_shows_the_code_but_never_the_platform_note()
    {
        var control = Control(CampaignChannel.InApp);
        control.DisableAdministratively(
            ChannelControlReason.Create("office_request", "internal note").Value,
            ChannelControlActor.System,
            Now
        );

        var inApp = Item(await HandleAsync(), "InApp");

        Assert.Equal(
            ("AdministrativelyDisabled", "office_request", null),
            (inApp.State, inApp.ReasonCode, inApp.BlockedUntilUtc)
        );
    }

    [Fact]
    public async Task An_expired_restriction_is_available_again_without_reason()
    {
        var control = Control(CampaignChannel.Push);
        control.Throttle(ChannelControlReason.InvalidTokens, Now.AddHours(1), ChannelControlActor.System, Now);

        var push = Item(await HandleAsync(now: Now.AddHours(2)), "Push");

        Assert.Equal(("Available", null, null), (push.State, push.ReasonCode, push.BlockedUntilUtc));
    }

    [Fact]
    public async Task A_switched_off_channel_is_not_available()
    {
        var status = await HandleAsync(pushEnabled: false);

        Assert.False(Item(status, "Push").Available);
        Assert.True(Item(status, "InApp").Available);
    }

    [Fact]
    public async Task Tells_whether_limits_are_measured_or_enforced()
    {
        Assert.Equal("Measure", (await HandleAsync()).LimitsMode);
        Assert.Equal("Enforce", (await HandleAsync(mode: FreeChannelsMode.Enforce)).LimitsMode);
    }

    private CampaignChannelControl Control(CampaignChannel channel)
    {
        var control = CampaignChannelControl.Open(Tenant, channel, Now).Value;
        _controls.Controls.Add(control);
        return control;
    }

    private static CampaignChannelStatusItem Item(CampaignChannelStatusResponse status, string channel) =>
        status.Channels.Single(c => c.Channel == channel);

    private Task<CampaignChannelStatusResponse> HandleAsync(
        bool pushEnabled = true,
        FreeChannelsMode mode = FreeChannelsMode.Measure,
        DateTime? now = null
    ) =>
        GetCampaignChannelStatusHandler.Handle(
            new GetCampaignChannelStatusQuery(Tenant),
            _controls,
            new CampaignChannelAvailability(
                Options.Create(
                    new CampaignChannelsOptions
                    {
                        Push = new CampaignChannelSwitch { Enabled = pushEnabled },
                        InApp = new CampaignChannelSwitch { Enabled = true },
                    }
                )
            ),
            new FakeFreeChannelLimitsReader(TestFreeChannelGuard.Limits(mode)),
            TestFreeChannelQuota.Create(_ledger, mode: mode, clock: new FixedClock(now ?? Now)),
            new FixedClock(now ?? Now),
            CancellationToken.None
        );
}
