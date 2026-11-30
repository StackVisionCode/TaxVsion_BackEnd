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
            new FixedClock(now ?? Now),
            CancellationToken.None
        );
}
