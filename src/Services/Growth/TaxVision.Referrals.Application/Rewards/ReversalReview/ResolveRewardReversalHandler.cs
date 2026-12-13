using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Platform.OperatorAudit;
using BuildingBlocks.Results;
using TaxVision.Referrals.Application.Abstractions;
using TaxVision.Referrals.Application.Common;
using TaxVision.Referrals.Application.Platform;
using TaxVision.Referrals.Application.Rewards.ClawbackWalletCreditReward;
using TaxVision.Referrals.Domain.Rewards;

namespace TaxVision.Referrals.Application.Rewards.ReversalReview;

public enum RewardReversalDecision
{
    /// <summary>Volver a pedir la reversa al Wallet, con los intentos en cero.</summary>
    Retry,

    /// <summary>Darla por perdida: el crédito se queda en el Wallet.</summary>
    WriteOff,
}

/// <summary>
/// Decisión del operador sobre un premio cuya reversa no se pudo aplicar (D-90). El premio es de la oficina
/// referidora: su tenant debe estar en contexto (lo fija el controlador). Exige motivo y queda en la auditoría.
/// </summary>
public sealed record ResolveRewardReversalCommand(
    Guid OwnerTenantId,
    Guid RewardCaseId,
    RewardReversalDecision Decision,
    string Reason,
    Guid ActorUserId,
    PlatformOperatorStamp? Operator = null
);

/// <summary>Estado final y, si se reintenta, la solicitud de reversa que el llamador publica al Wallet.</summary>
public sealed record ResolveRewardReversalResult(
    Guid RewardCaseId,
    ReferralRewardCaseStatus Status,
    WalletCreditRequest? Request
);

public static class ResolveRewardReversalHandler
{
    public static async Task<(
        Result<ResolveRewardReversalResult> Result,
        PlatformOperatorActionRecordedIntegrationEvent? OperatorAudit
    )> Handle(
        ResolveRewardReversalCommand command,
        IReferralRewardCaseRepository rewards,
        IReferralReversalSettingsRepository reversalSettings,
        IUnitOfWork unitOfWork,
        TimeProvider timeProvider,
        CancellationToken ct
    )
    {
        var actor = ApplicationGuards.EnsureActor(command.ActorUserId);
        if (actor.IsFailure)
            return (Result.Failure<ResolveRewardReversalResult>(actor.Error), null);

        if (!Enum.IsDefined(command.Decision))
            return (
                Result.Failure<ResolveRewardReversalResult>(
                    new Error("ReferralReward.InvalidAction", "The reversal decision is not supported.")
                ),
                null
            );

        if (PlatformReason.Create(command.Reason).IsFailure)
            return (Result.Failure<ResolveRewardReversalResult>(PlatformReason.Invalid), null);

        var reward = await rewards.GetByIdAsync(command.RewardCaseId, command.OwnerTenantId, ct);
        if (reward is null)
            return (
                Result.Failure<ResolveRewardReversalResult>(
                    new Error("ReferralReward.NotFound", "The referral reward does not exist.")
                ),
                null
            );

        var nowUtc = timeProvider.GetUtcNow().UtcDateTime;
        WalletCreditRequest? request = null;
        if (command.Decision == RewardReversalDecision.WriteOff)
        {
            var writtenOff = reward.WriteOffReversal(command.Reason, command.ActorUserId, nowUtc);
            if (writtenOff.IsFailure)
                return (Result.Failure<ResolveRewardReversalResult>(writtenOff.Error), null);
        }
        else
        {
            var retried = reward.RetryReversal(command.Reason, command.ActorUserId, nowUtc);
            if (retried.IsFailure)
                return (Result.Failure<ResolveRewardReversalResult>(retried.Error), null);

            // Primer intento de la nueva ronda: se cuenta ya y el llamador publica la solicitud.
            var settings = await reversalSettings.CurrentAsync(ct);
            var sent = reward.NoteReversalSent(settings.MaxReversalAttempts, command.ActorUserId, nowUtc);
            if (sent.IsFailure)
                return (Result.Failure<ResolveRewardReversalResult>(sent.Error), null);
            request = ClawbackWalletCreditRewardHandler.ReversalRequest(reward);
        }

        var audit = ReferralsOperatorAudit.Build(
            command.Operator,
            ReferralsOperatorAudit.RewardCaseReviewed,
            ReferralsOperatorAudit.RewardCaseResource,
            reward.Id.ToString(),
            reward.TenantId,
            new
            {
                Decision = command.Decision == RewardReversalDecision.Retry ? "RetryReversal" : "WriteOffReversal",
                Status = reward.Status.ToString(),
            },
            command.Reason
        );
        if (audit.IsFailure)
            return (Result.Failure<ResolveRewardReversalResult>(audit.Error), null);

        // Guardar antes de que el llamador publique la solicitud: si falla la publicación, el worker la reintenta.
        await unitOfWork.SaveChangesAsync(ct);
        return (Result.Success(new ResolveRewardReversalResult(reward.Id, reward.Status, request)), audit.Value);
    }
}
