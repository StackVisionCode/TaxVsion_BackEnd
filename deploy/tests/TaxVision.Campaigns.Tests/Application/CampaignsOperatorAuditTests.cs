using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using TaxVision.Campaigns.Application.ChannelControl;
using TaxVision.Campaigns.Application.ChannelControl.Commands;
using TaxVision.Campaigns.Application.FreeChannels;
using TaxVision.Campaigns.Application.Platform;
using TaxVision.Campaigns.Domain.Campaigns;
using TaxVision.Campaigns.Domain.ChannelControl;
using TaxVision.Campaigns.Domain.FreeChannels;
using TaxVision.Campaigns.Tests.Fakes;
using TaxVision.Campaigns.Tests.TestDoubles;

namespace TaxVision.Campaigns.Tests.Application;

/// <summary>
/// V2-F2-L09: la política de Push e In-App y el control del canal de una oficina dejan un registro de auditoría con
/// el sello del operador (valores y modos, sin notas libres). Sin sello no se registra nada.
/// </summary>
public sealed class CampaignsOperatorAuditTests
{
    private const string Reason = "Turning on the limits for launch";
    private static readonly Guid Admin = Guid.NewGuid();
    private static readonly Guid Office = Guid.NewGuid();
    private readonly FakeFreeChannelPolicyRepository _policies = new();
    private readonly FakeCampaignChannelControlRepository _controls = new();
    private readonly FakeUnitOfWork _unitOfWork = new();
    private readonly FakeMessageBus _bus = new();
    private readonly FixedClock _clock = new(TestFreeChannelGuard.Noon);

    [Fact]
    public async Task A_stamped_policy_change_records_before_and_after()
    {
        var result = await ChangePolicyAsync(
            new ChangeFreeChannelPolicyCommand(
                Reason,
                Admin,
                Mode: FreeChannelsMode.Enforce,
                PushPerDay: 2,
                PushPerSevenDays: 5,
                Operator: OperatorStamps.Operator
            )
        );

        Assert.True(result.IsSuccess);
        var audit = OperatorStamps.SingleAudit(_bus.Published);
        Assert.Equal(CampaignsOperatorAudit.FreeChannelPolicyChanged, audit.Action);
        Assert.Equal(CampaignsOperatorAudit.FreeChannelPolicyResource, audit.ResourceType);
        Assert.Equal((OperatorStamps.OperatorId, "Campaigns"), (audit.OperatorUserId, audit.SourceService));
        Assert.Equal(Reason, audit.Reason);
        Assert.Contains("\"mode\":\"Measure\"", audit.BeforeJson);
        Assert.Contains("\"mode\":\"Enforce\"", audit.AfterJson);
        Assert.Contains("\"pushPerDay\":2", audit.AfterJson);
        Assert.Contains("\"quietHoursStart\":\"21:00\"", audit.AfterJson);
        Assert.Contains("\"invalidDeviceSignalEnabled\":", audit.AfterJson);
    }

    [Fact]
    public async Task A_policy_change_without_a_stamp_records_nothing()
    {
        await ChangePolicyAsync(new ChangeFreeChannelPolicyCommand(Reason, Admin, DeviceFreshnessDays: 45));

        OperatorStamps.NoAudit(_bus.Published);
    }

    [Fact]
    public async Task A_rejected_policy_change_records_nothing()
    {
        var result = await ChangePolicyAsync(
            new ChangeFreeChannelPolicyCommand(Reason, Admin, PushPerDay: 1, Operator: OperatorStamps.Operator)
        );

        Assert.Equal(FreeChannelPolicyErrors.NoChange, result.Error);
        OperatorStamps.NoAudit(_bus.Published);
    }

    [Fact]
    public async Task A_stamped_channel_restriction_records_the_office_and_state_without_the_note()
    {
        var result = await SetControlAsync(
            CampaignChannelState.SuspendedForAbuse,
            "abuse_report",
            "Complaints from several clients",
            OperatorStamps.Operator
        );

        Assert.True(result.IsSuccess);
        var audit = OperatorStamps.SingleAudit(_bus.Published);
        Assert.Equal(CampaignsOperatorAudit.ChannelControlChanged, audit.Action);
        Assert.Equal(CampaignsOperatorAudit.ChannelControlResource, audit.ResourceType);
        Assert.Equal($"{Office}:Push", audit.ResourceId);
        Assert.Equal(Office, audit.TargetTenantId);
        Assert.Null(audit.BeforeJson);
        Assert.Contains("\"state\":\"SuspendedForAbuse\"", audit.AfterJson);
        Assert.Contains("\"reasonCode\":\"abuse_report\"", audit.AfterJson);
        Assert.DoesNotContain("Complaints", audit.AfterJson);
        Assert.Equal("Complaints from several clients", audit.Reason);
    }

    [Fact]
    public async Task Lifting_a_restriction_records_the_previous_state()
    {
        await SetControlAsync(CampaignChannelState.SuspendedForAbuse, "abuse_report", Reason, stamp: null);

        await SetControlAsync(CampaignChannelState.Available, "resolved", Reason, OperatorStamps.Operator);

        var audit = OperatorStamps.SingleAudit(_bus.Published);
        Assert.Contains("\"state\":\"SuspendedForAbuse\"", audit.BeforeJson);
        Assert.Contains("\"state\":\"Available\"", audit.AfterJson);
    }

    [Fact]
    public async Task A_channel_restriction_without_a_stamp_records_nothing()
    {
        await SetControlAsync(CampaignChannelState.AdministrativelyDisabled, "billing", Reason, stamp: null);

        OperatorStamps.NoAudit(_bus.Published);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("too short")]
    public async Task A_channel_restriction_without_an_operator_reason_is_rejected(string? reasonNote)
    {
        var result = await SetControlAsync(
            CampaignChannelState.SuspendedForAbuse,
            "abuse_report",
            reasonNote,
            OperatorStamps.Operator
        );

        Assert.Equal("Platform.ReasonInvalid", result.Error.Code);
        Assert.Empty(_controls.Controls);
        OperatorStamps.NoAudit(_bus.Published);
    }

    private Task<BuildingBlocks.Results.Result<FreeChannelPolicyResponse>> ChangePolicyAsync(
        ChangeFreeChannelPolicyCommand command
    ) => ChangeFreeChannelPolicyHandler.Handle(command, _policies, _unitOfWork, _bus, _clock, CancellationToken.None);

    private Task<BuildingBlocks.Results.Result<CampaignChannelControlResponse>> SetControlAsync(
        CampaignChannelState state,
        string reasonCode,
        string? reasonNote,
        PlatformOperatorStamp? stamp
    ) =>
        SetCampaignChannelControlHandler.Handle(
            new SetCampaignChannelControlCommand(
                Office,
                CampaignChannel.Push,
                state,
                reasonCode,
                reasonNote,
                null,
                Admin,
                stamp
            ),
            _controls,
            _unitOfWork,
            _bus,
            _clock,
            CancellationToken.None
        );
}
