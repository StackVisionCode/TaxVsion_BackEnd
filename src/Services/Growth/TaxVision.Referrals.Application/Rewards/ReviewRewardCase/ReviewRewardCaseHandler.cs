using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Platform.OperatorAudit;
using BuildingBlocks.Results;
using TaxVision.Referrals.Application.Abstractions;
using TaxVision.Referrals.Application.Common;
using TaxVision.Referrals.Application.Platform;
using TaxVision.Referrals.Domain.Rewards;

namespace TaxVision.Referrals.Application.Rewards.ReviewRewardCase;

public enum RewardReviewAction
{
    /// <summary>Retiene el premio (aún no acreditado) para revisarlo.</summary>
    Flag,

    /// <summary>Visto bueno: vuelve a la cola normal y se acredita al vencer su espera.</summary>
    Release,

    /// <summary>Rechazo: el premio se cancela y no se acredita.</summary>
    Reject,
}

/// <summary>
/// Revisión manual de un premio por el PlatformAdmin. El premio pertenece a la oficina referidora: su tenant debe estar
/// en contexto (lo fija el controlador). Toda acción exige un motivo y queda en el caso.
/// </summary>
public sealed record ReviewRewardCaseCommand(
    Guid OwnerTenantId,
    Guid RewardCaseId,
    RewardReviewAction Action,
    string Reason,
    Guid ActorUserId,
    string CorrelationId,
    PlatformOperatorStamp? Operator = null
);

public sealed record ReviewRewardCaseResult(Guid RewardCaseId, ReferralRewardCaseStatus Status);

public static class ReviewRewardCaseHandler
{
    /// <summary>
    /// Devuelve el resultado y, si fue un rechazo, el aviso al referidor como mensaje en cascada: Wolverine lo
    /// publica por el outbox de este mismo mensaje, junto con el cambio de estado. Con sello de operador también
    /// devuelve el registro de auditoría.
    /// </summary>
    public static async Task<(
        Result<ReviewRewardCaseResult> Result,
        object? Notice,
        PlatformOperatorActionRecordedIntegrationEvent? OperatorAudit
    )> Handle(
        ReviewRewardCaseCommand command,
        IReferralRewardCaseRepository rewards,
        IUnitOfWork unitOfWork,
        IReferralNoticeEvents noticeEvents,
        TimeProvider timeProvider,
        CancellationToken ct
    )
    {
        var reviewed = await ReviewAsync(command, rewards, timeProvider, ct);
        if (reviewed.IsFailure)
            return (Result.Failure<ReviewRewardCaseResult>(reviewed.Error), null, null);

        var reward = reviewed.Value;
        var audit = ReferralsOperatorAudit.Build(
            command.Operator,
            ReferralsOperatorAudit.RewardCaseReviewed,
            ReferralsOperatorAudit.RewardCaseResource,
            reward.Id.ToString(),
            reward.TenantId,
            new { Decision = command.Action.ToString(), Status = reward.Status.ToString() },
            command.Reason
        );
        if (audit.IsFailure)
            return (Result.Failure<ReviewRewardCaseResult>(audit.Error), null, null);

        await unitOfWork.SaveChangesAsync(ct);
        var notice =
            command.Action == RewardReviewAction.Reject
                ? noticeEvents.Rejected(ReferralRewardNotice.From(reward), "ReviewRejected", command.CorrelationId)
                : null;
        return (Result.Success(new ReviewRewardCaseResult(reward.Id, reward.Status)), notice, audit.Value);
    }

    private static async Task<Result<ReferralRewardCase>> ReviewAsync(
        ReviewRewardCaseCommand command,
        IReferralRewardCaseRepository rewards,
        TimeProvider timeProvider,
        CancellationToken ct
    )
    {
        var actor = ApplicationGuards.EnsureActor(command.ActorUserId);
        if (actor.IsFailure)
            return Result.Failure<ReferralRewardCase>(actor.Error);

        if (!Enum.IsDefined(command.Action))
        {
            return Result.Failure<ReferralRewardCase>(
                new Error("ReferralReward.InvalidAction", "The review action is not supported.")
            );
        }

        // Solo lo pide un operador: motivo de 10 a 500.
        if (PlatformReason.Create(command.Reason).IsFailure)
            return Result.Failure<ReferralRewardCase>(PlatformReason.Invalid);

        var reward = await rewards.GetByIdAsync(command.RewardCaseId, command.OwnerTenantId, ct);
        if (reward is null)
        {
            return Result.Failure<ReferralRewardCase>(
                new Error("ReferralReward.NotFound", "The referral reward does not exist.")
            );
        }

        var nowUtc = timeProvider.GetUtcNow().UtcDateTime;
        var changed = command.Action switch
        {
            RewardReviewAction.Flag => reward.FlagForReview(command.Reason, command.ActorUserId, nowUtc),
            RewardReviewAction.Release => reward.ReleaseFromReview(command.Reason, command.ActorUserId, nowUtc),
            _ => reward.Cancel(command.Reason, command.ActorUserId, nowUtc),
        };
        return changed.IsFailure ? Result.Failure<ReferralRewardCase>(changed.Error) : Result.Success(reward);
    }
}
