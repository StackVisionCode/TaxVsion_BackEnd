using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using TaxVision.Growth.Tests.Application.Fakes;
using TaxVision.Growth.Tests.Domain;
using TaxVision.Referrals.Application.Platform;
using TaxVision.Referrals.Application.Rewards.ReversalReview;
using TaxVision.Referrals.Application.Rewards.ReversalSettings;
using TaxVision.Referrals.Domain.Rewards;

namespace TaxVision.Growth.Tests.Application;

/// <summary>
/// Consola (D-90): reglas de reversa editables (ventana e intentos) y decisión del operador sobre una reversa que el
/// Wallet no aplicó: reintentar con intentos nuevos o darla por perdida, siempre con motivo y auditoría.
/// </summary>
public sealed class RewardReversalAdminHandlersTests
{
    private const string Reason = "Wallet balance was restored by the office";
    private static readonly PlatformOperatorStamp Stamp = new(
        Guid.Parse("8b2e3f40-5c6d-4e7f-9a01-b2c3d4e5f6a9"),
        "203.0.113.8",
        "trace-reversal"
    );
    private static readonly FixedTimeProvider Clock = new(new DateTimeOffset(GrowthTestData.NowUtc.AddDays(50)));

    [Fact]
    public async Task Without_a_row_the_rules_are_60_days_and_3_attempts()
    {
        var result = await GetReferralReversalSettingsHandler.Handle(
            new GetReferralReversalSettingsQuery(),
            new InMemoryReferralReversalSettingsRepository(),
            CancellationToken.None
        );

        Assert.Equal(60, result.Value.ReversalWindowDays);
        Assert.Equal(3, result.Value.MaxReversalAttempts);
        Assert.Null(result.Value.UpdatedByUserId);
    }

    [Fact]
    public async Task Updating_the_rules_saves_them_and_returns_the_operator_audit()
    {
        var repository = new InMemoryReferralReversalSettingsRepository(ReferralReversalSettings.Defaults());
        var unitOfWork = new GrantWalletCreditRewardHandlerTests.CountingUnitOfWork();

        var (result, audit) = await UpdateReferralReversalSettingsHandler.Handle(
            new UpdateReferralReversalSettingsCommand(GrowthTestData.ActorId, 45, 5, Reason, Stamp),
            repository,
            unitOfWork,
            Clock,
            CancellationToken.None
        );

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Code : null);
        Assert.Equal(45, repository.Settings!.ReversalWindowDays);
        Assert.Equal(5, result.Value.MaxReversalAttempts);
        Assert.Equal(GrowthTestData.ActorId, result.Value.UpdatedByUserId);
        Assert.NotNull(audit);
        Assert.Equal(ReferralsOperatorAudit.ReversalSettingsUpdated, audit.Action);
        Assert.Equal(Reason, audit.Reason);
    }

    [Theory]
    [InlineData(0, 3)]
    [InlineData(366, 3)]
    [InlineData(60, 0)]
    [InlineData(60, 11)]
    public async Task Updating_rejects_values_out_of_range(int windowDays, int attempts)
    {
        var repository = new InMemoryReferralReversalSettingsRepository();

        var (result, audit) = await UpdateReferralReversalSettingsHandler.Handle(
            new UpdateReferralReversalSettingsCommand(GrowthTestData.ActorId, windowDays, attempts, Reason, Stamp),
            repository,
            new GrantWalletCreditRewardHandlerTests.CountingUnitOfWork(),
            Clock,
            CancellationToken.None
        );

        Assert.Equal(ReferralReversalSettingsErrors.OutOfRange, result.Error);
        Assert.Null(audit);
        Assert.Null(repository.Settings);
    }

    [Fact]
    public async Task Updating_needs_a_reason()
    {
        var (result, _) = await UpdateReferralReversalSettingsHandler.Handle(
            new UpdateReferralReversalSettingsCommand(GrowthTestData.ActorId, 60, 3, null, Stamp),
            new InMemoryReferralReversalSettingsRepository(),
            new GrantWalletCreditRewardHandlerTests.CountingUnitOfWork(),
            Clock,
            CancellationToken.None
        );

        Assert.True(result.IsFailure);
    }

    [Fact]
    public async Task Retrying_a_reversal_in_review_asks_the_wallet_again_with_fresh_attempts()
    {
        var reward = InReview();

        var (result, audit) = await ResolveAsync(reward, RewardReversalDecision.Retry);

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Code : null);
        Assert.Equal(ReferralRewardCaseStatus.ClawbackPending, result.Value.Status);
        Assert.Equal(1, reward.ReversalAttempts);
        var request = Assert.IsType<TaxVision.Referrals.Application.Abstractions.WalletCreditRequest>(
            result.Value.Request
        );
        Assert.True(request.Reverse);
        Assert.Equal(reward.RewardAmountCents, request.AmountCents);
        Assert.NotNull(audit);
        Assert.Equal(ReferralsOperatorAudit.RewardCaseReviewed, audit.Action);
    }

    [Fact]
    public async Task Writing_off_a_reversal_closes_it_without_asking_the_wallet()
    {
        var reward = InReview();

        var (result, audit) = await ResolveAsync(reward, RewardReversalDecision.WriteOff);

        Assert.Equal(ReferralRewardCaseStatus.ReversalWrittenOff, result.Value.Status);
        Assert.Null(result.Value.Request);
        Assert.Equal(Reason, reward.StateReason);
        Assert.NotNull(audit);
    }

    [Fact]
    public async Task A_reward_that_is_not_in_reversal_review_cannot_be_resolved()
    {
        var reward = ReferralRewardReversalTests.CreditedReward();

        var (result, audit) = await ResolveAsync(reward, RewardReversalDecision.WriteOff);

        Assert.Equal("ReferralReward.NotInReversalReview", result.Error.Code);
        Assert.Null(audit);
        Assert.Equal(ReferralRewardCaseStatus.Granted, reward.Status);
    }

    private static Task<(
        BuildingBlocks.Results.Result<ResolveRewardReversalResult> Result,
        PlatformOperatorActionRecordedIntegrationEvent? OperatorAudit
    )> ResolveAsync(ReferralRewardCase reward, RewardReversalDecision decision) =>
        ResolveRewardReversalHandler.Handle(
            new ResolveRewardReversalCommand(
                reward.TenantId,
                reward.Id,
                decision,
                Reason,
                GrowthTestData.ActorId,
                Stamp
            ),
            new InMemoryReferralRewardCaseRepository(reward),
            new InMemoryReferralReversalSettingsRepository(),
            new GrantWalletCreditRewardHandlerTests.CountingUnitOfWork(),
            Clock,
            CancellationToken.None
        );

    private static ReferralRewardCase InReview()
    {
        var reward = ReferralRewardReversalTests.CreditedReward();
        var at = GrowthTestData.NowUtc.AddDays(41);
        Assert.True(reward.RequestClawback("refunded", GrowthTestData.ActorId, at, 60).IsSuccess);
        Assert.True(reward.NoteReversalSent(3, GrowthTestData.ActorId, at).Value);
        Assert.True(
            reward.RecordReversalFailure("Wallet.CreditConflict", true, 3, GrowthTestData.ActorId, at).IsSuccess
        );
        Assert.True(reward.IsInReversalReview);
        return reward;
    }
}
