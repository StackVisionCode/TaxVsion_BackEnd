using TaxVision.Campaigns.Application.Consent;
using TaxVision.Campaigns.Application.Platform;
using TaxVision.Campaigns.Domain.Consent;
using TaxVision.Campaigns.Tests.Fakes;
using TaxVision.Campaigns.Tests.TestDoubles;

namespace TaxVision.Campaigns.Tests.Application;

/// <summary>
/// F1-04 (D-74): la política de consentimiento se cambia desde la consola con motivo; solo se endurece, la prueba de
/// SMS no se apaga y cada cambio queda en el historial y en la auditoría del operador.
/// </summary>
public sealed class ChangeMarketingConsentPolicyHandlerTests
{
    private const string Reason = "Quieter evenings for clients";
    private static readonly Guid Admin = Guid.NewGuid();
    private readonly FakeMarketingConsentPolicyRepository _policies = new();
    private readonly FakeUnitOfWork _unitOfWork = new();
    private readonly FakeMessageBus _bus = new();
    private readonly FixedClock _clock = new(TestFreeChannelGuard.Noon);

    private Task<BuildingBlocks.Results.Result<MarketingConsentPolicyResponse>> ChangeAsync(
        ChangeMarketingConsentPolicyCommand command
    ) =>
        ChangeMarketingConsentPolicyHandler.Handle(
            command,
            _policies,
            _unitOfWork,
            _bus,
            _clock,
            CancellationToken.None
        );

    [Fact]
    public async Task A_tighter_window_is_saved_with_history_and_an_operator_audit()
    {
        var result = await ChangeAsync(
            new(
                Reason,
                Admin,
                SmsWindowOpens: new TimeOnly(9, 0),
                SmsWindowCloses: new TimeOnly(20, 0),
                Operator: OperatorStamps.Operator
            )
        );

        Assert.True(result.IsSuccess);
        Assert.Equal(("09:00", "20:00"), (result.Value.SmsWindowOpens, result.Value.SmsWindowCloses));
        Assert.Equal(1, _unitOfWork.SaveChangesCallCount);
        Assert.Equal("SmsWindow", Assert.Single(_policies.Stored!.Changes).Setting);
        var audit = OperatorStamps.SingleAudit(_bus.Published);
        Assert.Equal(CampaignsOperatorAudit.MarketingConsentPolicyChanged, audit.Action);
        Assert.Contains("\"smsWindowOpens\":\"09:00\"", audit.AfterJson);
    }

    [Fact]
    public async Task Turning_off_sms_proof_is_refused_and_nothing_is_saved()
    {
        var result = await ChangeAsync(new(Reason, Admin, SmsProofRequired: false));

        Assert.Equal(MarketingConsentPolicyErrors.SmsProofCannotBeDisabled, result.Error);
        Assert.Null(_policies.Stored);
        Assert.Equal(0, _unitOfWork.SaveChangesCallCount);
    }

    [Fact]
    public async Task A_window_looser_than_the_law_is_refused()
    {
        var result = await ChangeAsync(new(Reason, Admin, SmsWindowCloses: new TimeOnly(22, 0)));

        Assert.Equal(MarketingConsentPolicyErrors.SmsWindowOutsideLaw, result.Error);
        Assert.Null(_policies.Stored);
    }

    // D-79: el plazo de la prueba de una oficina purgada se edita en la consola, con historial y auditoría.
    [Fact]
    public async Task The_purged_proof_retention_is_saved_with_history_and_an_operator_audit()
    {
        var result = await ChangeAsync(
            new(Reason, Admin, Operator: OperatorStamps.Operator, PurgedProofRetentionYears: 6)
        );

        Assert.True(result.IsSuccess);
        Assert.Equal(6, result.Value.PurgedProofRetentionYears);
        Assert.Equal(1, _unitOfWork.SaveChangesCallCount);
        Assert.Equal("PurgedProofRetentionYears", Assert.Single(_policies.Stored!.Changes).Setting);
        Assert.Contains("\"purgedProofRetentionYears\":6", OperatorStamps.SingleAudit(_bus.Published).AfterJson);
    }

    [Fact]
    public async Task A_purged_proof_retention_outside_the_range_is_refused()
    {
        var result = await ChangeAsync(new(Reason, Admin, PurgedProofRetentionYears: 2));

        Assert.Equal(MarketingConsentPolicyErrors.PurgedProofRetentionOutOfRange, result.Error);
        Assert.Null(_policies.Stored);
    }
}
