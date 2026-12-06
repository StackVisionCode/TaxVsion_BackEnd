using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using TaxVision.Auth.Application.ApplicationAccess.Policy;
using TaxVision.Auth.Application.Platform;
using TaxVision.Auth.Application.Sessions.Policy;
using TaxVision.Auth.Domain.ApplicationAccess;

namespace TaxVision.Auth.Tests.Application;

/// <summary>V2-F2-L04: las políticas de plataforma de Auth quedan en la auditoría de operadores.</summary>
public sealed class PlatformPolicyOperatorAuditTests
{
    private readonly FakeMessageBus _bus = new();

    [Fact]
    public async Task Application_access_policy_records_operator_audit()
    {
        var result = await ChangeApplicationAccessPolicyHandler.Handle(
            new ChangeApplicationAccessPolicyCommand(
                "Pilot office rollout",
                AuthOperatorStamps.OperatorId,
                ApplicationAccessMode.Measure,
                AuthOperatorStamps.Operator
            ),
            new InMemoryApplicationAccessPolicies(),
            new FakeUnitOfWork(),
            _bus,
            CancellationToken.None
        );

        Assert.True(result.IsSuccess);
        var audit = AuthOperatorStamps.SingleAudit(_bus.Published);
        Assert.Equal(AuthOperatorAudit.ApplicationAccessPolicyChanged, audit.Action);
        Assert.Equal("Pilot office rollout", audit.Reason);
        Assert.Contains("Measure", audit.AfterJson);
        Assert.Equal("Auth", audit.SourceService);
    }

    [Fact]
    public async Task Short_reason_is_kept_out_of_the_record_without_failing()
    {
        var result = await ChangeApplicationAccessPolicyHandler.Handle(
            new ChangeApplicationAccessPolicyCommand(
                "ok",
                AuthOperatorStamps.OperatorId,
                ApplicationAccessMode.Measure,
                AuthOperatorStamps.Operator
            ),
            new InMemoryApplicationAccessPolicies(),
            new FakeUnitOfWork(),
            _bus,
            CancellationToken.None
        );

        Assert.True(result.IsSuccess);
        Assert.Null(AuthOperatorStamps.SingleAudit(_bus.Published).Reason);
    }

    [Fact]
    public async Task Portal_account_limit_policy_records_operator_audit()
    {
        var result = await ChangePortalAccountLimitPolicyHandler.Handle(
            new ChangePortalAccountLimitPolicyCommand(
                "Pilot office rollout",
                AuthOperatorStamps.OperatorId,
                ApplicationAccessMode.Measure,
                AuthOperatorStamps.Operator
            ),
            new InMemoryApplicationAccessPolicies(),
            new FakeUnitOfWork(),
            _bus,
            CancellationToken.None
        );

        Assert.True(result.IsSuccess);
        var audit = AuthOperatorStamps.SingleAudit(_bus.Published);
        Assert.Equal(AuthOperatorAudit.PortalAccountLimitPolicyChanged, audit.Action);
        Assert.Contains("Measure", audit.AfterJson);
    }

    [Fact]
    public async Task Session_policy_records_operator_audit()
    {
        var result = await UpdateSession(stamp: AuthOperatorStamps.Operator);

        Assert.True(result.IsSuccess);
        var audit = AuthOperatorStamps.SingleAudit(_bus.Published);
        Assert.Equal(AuthOperatorAudit.SessionPolicyUpdated, audit.Action);
        Assert.Contains("\"idleTimeoutMinutes\":30", audit.BeforeJson);
        Assert.Contains("\"idleTimeoutMinutes\":45", audit.AfterJson);
    }

    [Fact]
    public async Task Without_stamp_nothing_is_recorded()
    {
        var result = await UpdateSession(stamp: null);

        Assert.True(result.IsSuccess);
        Assert.Empty(_bus.Published.OfType<PlatformOperatorActionRecordedIntegrationEvent>());
    }

    private Task<BuildingBlocks.Results.Result<SessionPolicyView>> UpdateSession(PlatformOperatorStamp? stamp) =>
        UpdateSessionPolicyHandler.Handle(
            new UpdateSessionPolicyCommand(45, 60, 12, "Longer idle for the pilot", AuthOperatorStamps.OperatorId)
            {
                Operator = stamp,
            },
            new FakeSessionPolicyRepository(),
            new FakeSessionLifetimeGate(),
            new FakeAuthAuditWriter(),
            new FakeRequestContext(),
            new FakeCorrelationContext(),
            new FakeUnitOfWork(),
            _bus,
            CancellationToken.None
        );
}
