using BuildingBlocks.Messaging.WalletIntegrationEvents;
using BuildingBlocks.Results;
using BuildingBlocks.Tenancy;
using TaxVision.Referrals.Application.Abstractions;
using TaxVision.Referrals.Application.Rewards;
using TaxVision.Referrals.Application.Rewards.ClawbackWalletCreditReward;
using TaxVision.Referrals.Application.Rewards.GetReferralRewardNotice;
using TaxVision.Referrals.Application.Rewards.GrantWalletCreditReward;
using Wolverine;

namespace TaxVision.Growth.Api.IntegrationEvents;

/// <summary>
/// El Wallet respondió (<c>wallet.credit.applied.v1</c>) a una solicitud de Growth. Solo reaccionan las respuestas sobre la
/// referencia <c>referral-reward</c>; el resto es de otros servicios y se ignora. El evento viaja con el tenant del
/// referidor, que es el dueño del caso y queda en contexto por el middleware de eventos de integración.
/// <list type="bullet">
/// <item>Crédito aplicado → el caso queda <c>Granted</c> y se registra el beneficio.</item>
/// <item>Reversa aplicada, o «no había crédito que revertir» → el caso queda <c>Reversed</c>.</item>
/// <item>Reversa rechazada → cuenta como intento fallido; al agotar los intentos o con un error definitivo, el premio
/// pasa a revisión manual en la consola (D-90).</item>
/// <item>Crédito fallido → se registra y el caso sigue pendiente: el worker vuelve a pedirlo.</item>
/// </list>
/// </summary>
public static class WalletCreditAppliedConsumer
{
    private static readonly Guid SystemActor = PlatformTenant.Id;

    public static async Task Handle(
        WalletCreditAppliedIntegrationEvent message,
        IMessageBus bus,
        ILogger<WalletCreditAppliedIntegrationEventMarker> logger,
        CancellationToken ct
    )
    {
        if (!string.Equals(message.ReferenceType, WalletCreditRequest.ReferenceType, StringComparison.Ordinal))
            return;

        if (!message.Reverse)
        {
            if (!message.Succeeded || message.LedgerEntryId is not { } ledgerEntryId)
            {
                logger.LogWarning(
                    "Wallet could not credit reward {RewardCaseId}: {ErrorCode}. It stays pending and will be re-requested.",
                    message.ReferenceId,
                    message.ErrorCode
                );
                return;
            }

            var credited = await bus.InvokeAsync<Result<ConfirmWalletCreditRewardOutcome>>(
                new ConfirmWalletCreditRewardCommand(message.TenantId, message.ReferenceId, ledgerEntryId, SystemActor),
                ct
            );
            EnsureApplied(credited);
            if (credited.Value == ConfirmWalletCreditRewardOutcome.Granted)
                await NotifyAsync(
                    bus,
                    message,
                    reward => ReferralRewardEvents.Granted(reward, ledgerEntryId, message.CorrelationId),
                    ct
                );
            return;
        }

        var creditMissing = !message.Succeeded && message.ErrorCode == WalletReversalErrors.CreditNotFound;
        if (!message.Succeeded && !creditMissing)
        {
            var failed = await bus.InvokeAsync<Result<RecordWalletReversalFailureOutcome>>(
                new RecordWalletReversalFailureCommand(
                    message.TenantId,
                    message.ReferenceId,
                    message.ErrorCode,
                    SystemActor
                ),
                ct
            );
            EnsureApplied(failed);
            return;
        }

        var reversed = await bus.InvokeAsync<Result<ConfirmWalletReversalOutcome>>(
            new ConfirmWalletReversalCommand(message.TenantId, message.ReferenceId, SystemActor, creditMissing),
            ct
        );
        EnsureApplied(reversed);
        if (reversed.Value == ConfirmWalletReversalOutcome.Reversed)
            await NotifyAsync(
                bus,
                message,
                reward => ReferralRewardEvents.Reversed(reward, message.EventId, message.CorrelationId),
                ct
            );
    }

    // Aviso al referidor, solo la primera vez (una reentrega no vuelve a avisar).
    private static async Task NotifyAsync<T>(
        IMessageBus bus,
        WalletCreditAppliedIntegrationEvent message,
        Func<ReferralRewardNotice, T> build,
        CancellationToken ct
    )
    {
        var reward = await bus.InvokeAsync<Result<ReferralRewardNotice?>>(
            new GetReferralRewardNoticeQuery(message.TenantId, message.ReferenceId),
            ct
        );
        if (reward.IsSuccess && reward.Value is { } found)
            await bus.PublishAsync(build(found));
    }

    private static void EnsureApplied<T>(Result<T> result)
    {
        if (result.IsFailure)
            throw GrowthErrorClassification.ToException(result.Error);
    }
}

/// <summary>Marcador solo para tipar el logger del consumer estático.</summary>
public sealed class WalletCreditAppliedIntegrationEventMarker;
