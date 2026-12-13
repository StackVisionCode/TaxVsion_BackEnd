using TaxVision.Referrals.Domain.Rewards;

namespace TaxVision.Growth.Tests.Domain;

/// <summary>
/// Reversa del premio (D-90): solo dentro de la ventana desde el crédito, con un tope de intentos al Wallet y, al
/// agotarlos, revisión manual donde un operador reintenta o la da por perdida.
/// </summary>
public sealed class ReferralRewardReversalTests
{
    private const int Window = 60;
    private const int MaxAttempts = 3;
    private static readonly DateTime CreditedAt = GrowthTestData.NowUtc.AddDays(40);

    [Fact]
    public void A_refund_inside_the_window_asks_the_wallet_for_the_reversal()
    {
        var reward = CreditedReward();

        var result = reward.RequestClawback("refunded", GrowthTestData.ActorId, CreditedAt.AddDays(59), Window);

        Assert.True(result.IsSuccess);
        Assert.Equal(ReferralRewardCaseStatus.ClawbackPending, reward.Status);
        Assert.Equal(CreditedAt.AddDays(59), reward.ReversalRequestedAtUtc);
    }

    [Fact]
    public void A_refund_after_the_window_keeps_the_reward_and_is_not_reversed()
    {
        var reward = CreditedReward();

        var result = reward.RequestClawback("refunded", GrowthTestData.ActorId, CreditedAt.AddDays(61), Window);

        Assert.True(result.IsSuccess);
        Assert.Equal(ReferralRewardCaseStatus.ReversalExpired, reward.Status);
        Assert.Contains("60", reward.StateReason);
        Assert.Equal(0, reward.ReversalAttempts);
    }

    [Fact]
    public void The_wallet_is_asked_at_most_the_maximum_attempts_then_the_reward_goes_to_manual_review()
    {
        var reward = PendingReversal();

        for (var i = 0; i < MaxAttempts; i++)
            Assert.True(reward.NoteReversalSent(MaxAttempts, GrowthTestData.ActorId, CreditedAt.AddDays(2)).Value);
        var fourth = reward.NoteReversalSent(MaxAttempts, GrowthTestData.ActorId, CreditedAt.AddDays(3));

        Assert.True(fourth.IsSuccess);
        Assert.False(fourth.Value);
        Assert.Equal(MaxAttempts, reward.ReversalAttempts);
        Assert.Equal(ReferralRewardCaseStatus.ManualReview, reward.Status);
        Assert.True(reward.IsInReversalReview);
    }

    [Fact]
    public void A_failed_answer_before_the_last_attempt_keeps_the_reversal_pending()
    {
        var reward = PendingReversal();
        reward.NoteReversalSent(MaxAttempts, GrowthTestData.ActorId, CreditedAt.AddDays(2));

        var result = reward.RecordReversalFailure(
            "Wallet.RewardBalanceInsufficient",
            definitive: false,
            MaxAttempts,
            GrowthTestData.ActorId,
            CreditedAt.AddDays(2)
        );

        Assert.True(result.IsSuccess);
        Assert.Equal(ReferralRewardCaseStatus.ClawbackPending, reward.Status);
        Assert.Equal("Wallet.RewardBalanceInsufficient", reward.FailureCode);
    }

    [Fact]
    public void A_failed_answer_on_the_last_attempt_moves_the_reward_to_manual_review()
    {
        var reward = PendingReversal();
        for (var i = 0; i < MaxAttempts; i++)
            reward.NoteReversalSent(MaxAttempts, GrowthTestData.ActorId, CreditedAt.AddDays(2));

        reward.RecordReversalFailure(
            "Wallet.InsufficientFunds",
            definitive: false,
            MaxAttempts,
            GrowthTestData.ActorId,
            CreditedAt.AddDays(2)
        );

        Assert.Equal(ReferralRewardCaseStatus.ManualReview, reward.Status);
        Assert.True(reward.IsInReversalReview);
    }

    [Fact]
    public void A_definitive_wallet_error_goes_straight_to_manual_review()
    {
        var reward = PendingReversal();
        reward.NoteReversalSent(MaxAttempts, GrowthTestData.ActorId, CreditedAt.AddDays(2));

        reward.RecordReversalFailure(
            "Wallet.ReversalExceedsCredit",
            definitive: true,
            MaxAttempts,
            GrowthTestData.ActorId,
            CreditedAt.AddDays(2)
        );

        Assert.Equal(ReferralRewardCaseStatus.ManualReview, reward.Status);
        Assert.Equal("Wallet.ReversalExceedsCredit", reward.FailureCode);
    }

    [Fact]
    public void The_operator_can_retry_the_reversal_with_fresh_attempts()
    {
        var reward = InReversalReview();

        var result = reward.RetryReversal(
            "Balance topped up by rewards",
            GrowthTestData.ActorId,
            CreditedAt.AddDays(5)
        );

        Assert.True(result.IsSuccess);
        Assert.Equal(ReferralRewardCaseStatus.ClawbackPending, reward.Status);
        Assert.Equal(0, reward.ReversalAttempts);
        Assert.Null(reward.FailureCode);
    }

    [Fact]
    public void The_operator_can_write_off_the_reversal()
    {
        var reward = InReversalReview();

        var result = reward.WriteOffReversal(
            "Office closed its account",
            GrowthTestData.ActorId,
            CreditedAt.AddDays(5)
        );

        Assert.True(result.IsSuccess);
        Assert.Equal(ReferralRewardCaseStatus.ReversalWrittenOff, reward.Status);
        Assert.Equal("Office closed its account", reward.StateReason);
    }

    [Fact]
    public void A_reward_in_reversal_review_cannot_be_released_or_cancelled()
    {
        var reward = InReversalReview();

        Assert.True(reward.ReleaseFromReview("looks fine", GrowthTestData.ActorId, CreditedAt.AddDays(5)).IsFailure);
        Assert.True(reward.Cancel("not needed", GrowthTestData.ActorId, CreditedAt.AddDays(5)).IsFailure);
    }

    [Fact]
    public void Retry_and_write_off_only_apply_to_a_reversal_in_review()
    {
        var reward = CreditedReward();

        Assert.True(reward.RetryReversal("retry it", GrowthTestData.ActorId, CreditedAt).IsFailure);
        Assert.True(reward.WriteOffReversal("write it off", GrowthTestData.ActorId, CreditedAt).IsFailure);
    }

    [Fact]
    public void The_credit_time_starts_the_window()
    {
        var reward = CreditedReward();

        Assert.Equal(CreditedAt, reward.GrantedAtUtc);
    }

    internal static ReferralRewardCase CreditedReward()
    {
        var program = GrowthTestData.CreateActiveTenantReferralProgram();
        var attribution = GrowthTestData.CreateActiveAttribution(program, GrowthTestData.CreateReferralCode(program));
        var qualification = GrowthTestData.CreateQualifiedReferral(program, attribution);
        Assert.True(attribution.MarkQualified(GrowthTestData.ActorId, GrowthTestData.NowUtc.AddDays(1)).IsSuccess);
        var reward = ReferralRewardCase
            .Request(
                program,
                attribution,
                qualification,
                "reward-reversal",
                GrowthTestData.Sha('9'),
                GrowthTestData.ActorId,
                GrowthTestData.NowUtc.AddDays(1)
            )
            .Value;
        Assert.True(reward.BeginGrant(GrowthTestData.ActorId, CreditedAt.AddMinutes(-1)).IsSuccess);
        Assert.True(reward.ConfirmGranted("wallet-credit:1", GrowthTestData.ActorId, CreditedAt).IsSuccess);
        return reward;
    }

    private static ReferralRewardCase PendingReversal()
    {
        var reward = CreditedReward();
        Assert.True(
            reward.RequestClawback("refunded", GrowthTestData.ActorId, CreditedAt.AddDays(1), Window).IsSuccess
        );
        return reward;
    }

    private static ReferralRewardCase InReversalReview()
    {
        var reward = PendingReversal();
        reward.NoteReversalSent(MaxAttempts, GrowthTestData.ActorId, CreditedAt.AddDays(2));
        reward.RecordReversalFailure(
            "Wallet.CreditConflict",
            definitive: true,
            MaxAttempts,
            GrowthTestData.ActorId,
            CreditedAt.AddDays(2)
        );
        return reward;
    }
}
