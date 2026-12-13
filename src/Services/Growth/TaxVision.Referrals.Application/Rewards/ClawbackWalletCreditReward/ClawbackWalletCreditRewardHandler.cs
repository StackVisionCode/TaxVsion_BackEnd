using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using BuildingBlocks.Tenancy;
using Microsoft.Extensions.Logging;
using TaxVision.Referrals.Application.Abstractions;
using TaxVision.Referrals.Application.Common;
using TaxVision.Referrals.Domain.Rewards;

namespace TaxVision.Referrals.Application.Rewards.ClawbackWalletCreditReward;

/// <summary>
/// El pago del referido fue reembolsado o disputado: el premio del referidor deja de corresponder.
/// <paramref name="RefundedCents"/> es el total reembolsado del pago (null = pérdida total, p. ej. un chargeback
/// perdido). Un reembolso PARCIAL no revierte el premio: solo el total.
/// </summary>
public sealed record ClawbackWalletCreditRewardCommand(
    Guid PaymentId,
    long? RefundedCents,
    string Reason,
    Guid ActorUserId
);

/// <summary>
/// El Wallet respondió sobre la reversa (aplicada, o «no había crédito que revertir»): se cierra el caso.
/// <paramref name="CreditMissing"/>: el Wallet dijo que no encontró el crédito.
/// </summary>
public sealed record ConfirmWalletReversalCommand(
    Guid TenantId,
    Guid RewardCaseId,
    Guid ActorUserId,
    bool CreditMissing = false
);

public enum ConfirmWalletReversalOutcome
{
    Reversed,
    AlreadyReversed,

    /// <summary>El Wallet no encontró un crédito que sí se confirmó: el premio pasó a revisión manual.</summary>
    NotReversed,
}

/// <summary>El Wallet respondió que NO aplicó la reversa (<paramref name="ErrorCode"/>): cuenta como intento fallido.</summary>
public sealed record RecordWalletReversalFailureCommand(
    Guid TenantId,
    Guid RewardCaseId,
    string? ErrorCode,
    Guid ActorUserId
);

public enum RecordWalletReversalFailureOutcome
{
    /// <summary>Quedan intentos: el worker la vuelve a pedir.</summary>
    StillPending,

    /// <summary>Error definitivo o último intento: el premio espera la decisión de un operador.</summary>
    MovedToManualReview,

    /// <summary>El caso ya no esperaba la reversa (respuesta tardía o repetida).</summary>
    Ignored,
}

/// <summary>Códigos del Wallet al rechazar una reversa. Los definitivos no se reintentan.</summary>
public static class WalletReversalErrors
{
    public const string CreditNotFound = "Wallet.CreditNotFound";
    public const string ReversalExceedsCredit = "Wallet.ReversalExceedsCredit";
    public const string CreditConflict = "Wallet.CreditConflict";

    /// <summary>Saldo de premios o saldo total insuficiente (y cualquier otro código) sí se reintenta.</summary>
    public static bool IsDefinitive(string? code) => code is CreditNotFound or ReversalExceedsCredit or CreditConflict;
}

/// <summary>Resultado del clawback: qué pasó y, si hay que pedir la reversa al Wallet, la solicitud a publicar.</summary>
public sealed record ClawbackWalletCreditRewardResult(
    ClawbackWalletCreditRewardOutcome Outcome,
    WalletCreditRequest? Request,
    // El premio cancelado antes de acreditarse, para avisarle al referidor.
    ReferralRewardNotice? Reward = null
);

public enum ClawbackWalletCreditRewardOutcome
{
    /// <summary>El pago no generó ningún premio (sin referido, o no calificó).</summary>
    NoReward,

    /// <summary>Reembolso parcial: el premio se mantiene.</summary>
    PartialRefundIgnored,

    /// <summary>El premio aún no se había acreditado: se canceló sin tocar el Wallet.</summary>
    Cancelled,

    /// <summary>
    /// El premio ya acreditado quedó en <c>ClawbackPending</c> y se PIDIÓ la reversa al Wallet por evento; el caso pasa a
    /// <c>Reversed</c> cuando el Wallet responde (<see cref="ConfirmWalletReversalHandler"/>).
    /// </summary>
    ReversalRequested,

    /// <summary>El caso ya estaba cancelado/revertido/fallido: nada que hacer (reentrega del evento).</summary>
    AlreadyHandled,

    /// <summary>El reembolso llegó pasada la ventana de reversa: el premio se queda y no se pide nada al Wallet.</summary>
    ReversalWindowElapsed,

    /// <summary>Se agotaron los intentos de reversa: el premio quedó en revisión manual.</summary>
    MovedToManualReview,
}

/// <summary>
/// Revierte el premio de un pago reembolsado. Mismo esquema por EVENTO que el crédito (sin M2M): se guarda el estado y se
/// PIDE la reversa al Wallet; su respuesta cierra el caso. Es idempotente por referencia, así que reentregar es seguro.
/// <list type="bullet">
/// <item><c>Requested</c> → se cancela (nada se acreditó).</item>
/// <item><c>PendingGrant</c>/<c>Granted</c>/<c>Vested</c> → <c>ClawbackPending</c>, reversa en el Wallet y <c>Reversed</c>.
/// Si el Wallet dice que no hay crédito que revertir (el crédito nunca se hizo), el caso igual queda revertido.</item>
/// </list>
/// </summary>
public static class ClawbackWalletCreditRewardHandler
{
    internal static WalletCreditRequest ReversalRequest(ReferralRewardCase reward) =>
        new(
            reward.TenantId,
            reward.Id,
            reward.RewardAmountCents,
            reward.RewardCurrency!,
            "Referral reward reversed: the referred payment was refunded",
            Reverse: true
        );

    public static async Task<Result<ClawbackWalletCreditRewardResult>> Handle(
        ClawbackWalletCreditRewardCommand command,
        IReferralRewardCaseRepository rewards,
        IReferralReversalSettingsRepository reversalSettings,
        ITenantContext tenantContext,
        IUnitOfWork unitOfWork,
        TimeProvider timeProvider,
        ILogger<ClawbackWalletCreditRewardCommand> logger,
        CancellationToken ct
    )
    {
        var actor = ApplicationGuards.EnsureActor(command.ActorUserId);
        if (actor.IsFailure)
            return Result.Failure<ClawbackWalletCreditRewardResult>(actor.Error);

        // Evento de sistema: si el mensaje no trae un tenant en contexto, se actúa como plataforma para el lookup por pago.
        if (!tenantContext.HasTenant)
            tenantContext.SetTenant(PlatformTenant.Id);

        var reward = await rewards.GetByPaymentAsync(command.PaymentId, ct);
        if (reward is null || reward.RewardType != ReferralRewardType.WalletCredit)
            return Result.Success(
                new ClawbackWalletCreditRewardResult(ClawbackWalletCreditRewardOutcome.NoReward, null)
            );

        if (command.RefundedCents is { } refunded && refunded < reward.PricePaidCents)
            return Result.Success(
                new ClawbackWalletCreditRewardResult(ClawbackWalletCreditRewardOutcome.PartialRefundIgnored, null)
            );

        // El premio pertenece al tenant referidor: las escrituras siguientes se hacen en SU contexto.
        tenantContext.SetTenant(reward.TenantId);
        var nowUtc = timeProvider.GetUtcNow().UtcDateTime;

        var settings = await reversalSettings.CurrentAsync(ct);
        switch (reward.Status)
        {
            case ReferralRewardCaseStatus.Cancelled
            or ReferralRewardCaseStatus.Reversed
            or ReferralRewardCaseStatus.Failed
            or ReferralRewardCaseStatus.ReversalExpired
            or ReferralRewardCaseStatus.ReversalWrittenOff:
            // Ya espera la decisión de un operador sobre la reversa.
            case ReferralRewardCaseStatus.ManualReview when reward.IsInReversalReview:
                return Result.Success(
                    new ClawbackWalletCreditRewardResult(ClawbackWalletCreditRewardOutcome.AlreadyHandled, null)
                );

            // Retenido (disputa abierta o revisión del admin) sin crédito hecho: se cancela igual que uno en espera.
            case ReferralRewardCaseStatus.Requested:
            case ReferralRewardCaseStatus.ManualReview when reward.MaterializedBenefitReference is null:
            {
                var cancelled = reward.Cancel(command.Reason, command.ActorUserId, nowUtc);
                if (cancelled.IsFailure)
                    return Result.Failure<ClawbackWalletCreditRewardResult>(cancelled.Error);

                await unitOfWork.SaveChangesAsync(ct);
                logger.LogInformation(
                    "Reward {RewardCaseId} cancelled before crediting: payment {PaymentId} was refunded.",
                    reward.Id,
                    command.PaymentId
                );
                return Result.Success(
                    new ClawbackWalletCreditRewardResult(
                        ClawbackWalletCreditRewardOutcome.Cancelled,
                        null,
                        ReferralRewardNotice.From(reward)
                    )
                );
            }

            case ReferralRewardCaseStatus.ClawbackPending:
                break; // se retoma la reversa abajo

            default:
            {
                var requested = reward.RequestClawback(
                    command.Reason,
                    command.ActorUserId,
                    nowUtc,
                    settings.ReversalWindowDays
                );
                if (requested.IsFailure)
                    return Result.Failure<ClawbackWalletCreditRewardResult>(requested.Error);

                if (reward.Status == ReferralRewardCaseStatus.ReversalExpired)
                {
                    await unitOfWork.SaveChangesAsync(ct);
                    logger.LogWarning(
                        "Reward {RewardCaseId} (tenant {TenantId}) not reversed: payment {PaymentId} was refunded after the {WindowDays}-day reversal window.",
                        reward.Id,
                        reward.TenantId,
                        command.PaymentId,
                        settings.ReversalWindowDays
                    );
                    return Result.Success(
                        new ClawbackWalletCreditRewardResult(
                            ClawbackWalletCreditRewardOutcome.ReversalWindowElapsed,
                            null
                        )
                    );
                }

                break;
            }
        }

        // Se pide la reversa al Wallet por evento, con tope de intentos. El caso queda ClawbackPending hasta que el
        // Wallet responda; sin respuesta, el worker la vuelve a pedir (el Wallet es idempotente por referencia).
        var sent = reward.NoteReversalSent(settings.MaxReversalAttempts, command.ActorUserId, nowUtc);
        if (sent.IsFailure)
            return Result.Failure<ClawbackWalletCreditRewardResult>(sent.Error);

        await unitOfWork.SaveChangesAsync(ct);
        if (!sent.Value)
        {
            logger.LogWarning(
                "Reward {RewardCaseId} (tenant {TenantId}) moved to manual review: reversal attempts exhausted.",
                reward.Id,
                reward.TenantId
            );
            return Result.Success(
                new ClawbackWalletCreditRewardResult(ClawbackWalletCreditRewardOutcome.MovedToManualReview, null)
            );
        }

        logger.LogInformation(
            "Wallet reversal requested for reward {RewardCaseId} (tenant {TenantId}): payment {PaymentId} was refunded.",
            reward.Id,
            reward.TenantId,
            command.PaymentId
        );
        return Result.Success(
            new ClawbackWalletCreditRewardResult(
                ClawbackWalletCreditRewardOutcome.ReversalRequested,
                ReversalRequest(reward)
            )
        );
    }
}

/// <summary>
/// Pide de nuevo al Wallet la reversa de un caso que sigue en <c>ClawbackPending</c> sin respuesta (lo dispara el worker).
/// </summary>
public sealed record ResendWalletReversalCommand(Guid TenantId, Guid RewardCaseId, Guid ActorUserId);

public static class ResendWalletReversalHandler
{
    public static async Task<Result<WalletCreditRequest?>> Handle(
        ResendWalletReversalCommand command,
        IReferralRewardCaseRepository rewards,
        IReferralReversalSettingsRepository reversalSettings,
        IUnitOfWork unitOfWork,
        TimeProvider timeProvider,
        CancellationToken ct
    )
    {
        var actor = ApplicationGuards.EnsureActor(command.ActorUserId);
        if (actor.IsFailure)
            return Result.Failure<WalletCreditRequest?>(actor.Error);

        var reward = await rewards.GetByIdAsync(command.RewardCaseId, command.TenantId, ct);
        if (reward is null || reward.Status != ReferralRewardCaseStatus.ClawbackPending)
            return Result.Success<WalletCreditRequest?>(null); // ya se resolvió: nada que reintentar

        // Con los intentos agotados no se pide más: el premio pasa a revisión manual.
        var settings = await reversalSettings.CurrentAsync(ct);
        var sent = reward.NoteReversalSent(
            settings.MaxReversalAttempts,
            command.ActorUserId,
            timeProvider.GetUtcNow().UtcDateTime
        );
        if (sent.IsFailure)
            return Result.Failure<WalletCreditRequest?>(sent.Error);

        await unitOfWork.SaveChangesAsync(ct);
        return Result.Success(sent.Value ? ClawbackWalletCreditRewardHandler.ReversalRequest(reward) : null);
    }
}

/// <summary>
/// El Wallet respondió sobre la reversa (aplicada, o «no había crédito que revertir»): el caso queda <c>Reversed</c> y el
/// beneficio registrado se marca revertido. Idempotente: reentregar el evento no duplica nada.
/// </summary>
public static class ConfirmWalletReversalHandler
{
    public static async Task<Result<ConfirmWalletReversalOutcome>> Handle(
        ConfirmWalletReversalCommand command,
        IReferralRewardCaseRepository rewards,
        IReferrerBenefitRepository benefits,
        IUnitOfWork unitOfWork,
        TimeProvider timeProvider,
        ILogger<ConfirmWalletReversalCommand> logger,
        CancellationToken ct
    )
    {
        var actor = ApplicationGuards.EnsureActor(command.ActorUserId);
        if (actor.IsFailure)
            return Result.Failure<ConfirmWalletReversalOutcome>(actor.Error);

        var reward = await rewards.GetByIdAsync(command.RewardCaseId, command.TenantId, ct);
        if (reward is null)
        {
            return Result.Failure<ConfirmWalletReversalOutcome>(
                new Error("ReferralReward.NotFound", "The referral reward does not exist.")
            );
        }

        if (reward.Status == ReferralRewardCaseStatus.Reversed)
            return Result.Success(ConfirmWalletReversalOutcome.AlreadyReversed);

        var nowUtc = timeProvider.GetUtcNow().UtcDateTime;

        // Sin crédito en el Wallet pero con crédito confirmado aquí: no cuadra, lo decide un operador.
        if (command.CreditMissing && reward.MaterializedBenefitReference is not null)
        {
            var failed = reward.RecordReversalFailure(
                WalletReversalErrors.CreditNotFound,
                definitive: true,
                maxAttempts: 1,
                command.ActorUserId,
                nowUtc
            );
            if (failed.IsFailure)
                return Result.Failure<ConfirmWalletReversalOutcome>(failed.Error);

            await unitOfWork.SaveChangesAsync(ct);
            logger.LogWarning(
                "Reward {RewardCaseId} (tenant {TenantId}) moved to manual review: the wallet did not find its confirmed credit.",
                reward.Id,
                reward.TenantId
            );
            return Result.Success(ConfirmWalletReversalOutcome.NotReversed);
        }

        var reversed = reward.ConfirmReversed(command.ActorUserId, nowUtc);
        if (reversed.IsFailure)
            return Result.Failure<ConfirmWalletReversalOutcome>(reversed.Error);

        var benefit = await benefits.GetByRewardCaseAsync(reward.Id, reward.TenantId, ct);
        benefit?.MarkReversed(nowUtc);

        await unitOfWork.SaveChangesAsync(ct);
        logger.LogInformation(
            "Reward {RewardCaseId} reversed in the wallet of tenant {TenantId}.",
            reward.Id,
            reward.TenantId
        );
        return Result.Success(ConfirmWalletReversalOutcome.Reversed);
    }
}

/// <summary>
/// El Wallet no aplicó la reversa. Cuenta como intento fallido: un error definitivo, o el último intento, deja el premio
/// en revisión manual (D-90); si quedan intentos, sigue pendiente y el worker la vuelve a pedir pasado un rato.
/// </summary>
public static class RecordWalletReversalFailureHandler
{
    public static async Task<Result<RecordWalletReversalFailureOutcome>> Handle(
        RecordWalletReversalFailureCommand command,
        IReferralRewardCaseRepository rewards,
        IReferralReversalSettingsRepository reversalSettings,
        IUnitOfWork unitOfWork,
        TimeProvider timeProvider,
        ILogger<RecordWalletReversalFailureCommand> logger,
        CancellationToken ct
    )
    {
        var actor = ApplicationGuards.EnsureActor(command.ActorUserId);
        if (actor.IsFailure)
            return Result.Failure<RecordWalletReversalFailureOutcome>(actor.Error);

        var reward = await rewards.GetByIdAsync(command.RewardCaseId, command.TenantId, ct);
        if (reward is null || reward.Status != ReferralRewardCaseStatus.ClawbackPending)
            return Result.Success(RecordWalletReversalFailureOutcome.Ignored);

        var settings = await reversalSettings.CurrentAsync(ct);
        var recorded = reward.RecordReversalFailure(
            command.ErrorCode ?? string.Empty,
            WalletReversalErrors.IsDefinitive(command.ErrorCode),
            settings.MaxReversalAttempts,
            command.ActorUserId,
            timeProvider.GetUtcNow().UtcDateTime
        );
        if (recorded.IsFailure)
            return Result.Failure<RecordWalletReversalFailureOutcome>(recorded.Error);

        await unitOfWork.SaveChangesAsync(ct);
        var outcome =
            reward.Status == ReferralRewardCaseStatus.ManualReview
                ? RecordWalletReversalFailureOutcome.MovedToManualReview
                : RecordWalletReversalFailureOutcome.StillPending;
        logger.LogWarning(
            "Wallet did not reverse reward {RewardCaseId} (tenant {TenantId}): {ErrorCode}, attempt {Attempt}/{MaxAttempts} -> {Outcome}.",
            reward.Id,
            reward.TenantId,
            command.ErrorCode,
            reward.ReversalAttempts,
            settings.MaxReversalAttempts,
            outcome
        );
        return Result.Success(outcome);
    }
}
