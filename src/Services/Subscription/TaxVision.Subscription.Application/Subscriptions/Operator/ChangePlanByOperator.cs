using System.Globalization;
using BuildingBlocks.Common;
using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Messaging.SubscriptionIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Platform.OperatorAudit;
using BuildingBlocks.Results;
using TaxVision.Subscription.Application.Abstractions;
using TaxVision.Subscription.Application.Catalog.Confirmation;
using TaxVision.Subscription.Application.Platform;
using TaxVision.Subscription.Domain.Subscriptions;
using Wolverine;

namespace TaxVision.Subscription.Application.Subscriptions.Operator;

/// <summary>V2-F6-L05: el operador cambia el plan, la edición o el ciclo de una oficina con el token de la vista previa.</summary>
public sealed record ChangePlanByOperatorCommand(
    Guid TenantId,
    string PlanCode,
    string? BillingCycle,
    string? PreviewToken,
    string? Reason,
    Guid OperatorUserId,
    PlatformOperatorStamp? Operator = null
);

public static class PlanChangePreviewErrors
{
    public static readonly Error Required = new(
        "Subscription.PlanChangePreviewRequired",
        "Preview the plan change first and send its preview token."
    );

    public static readonly Error Expired = new(
        "Subscription.PlanChangePreviewExpired",
        "The preview expired. Preview the plan change again and confirm."
    );

    public static readonly Error Stale = new(
        "Subscription.PlanChangePreviewStale",
        "Something changed since the preview. Preview it again and confirm."
    );
}

/// <summary>PW-05: la propuesta quedó guardada y espera la aprobación de la oficina hasta <paramref name="ExpiresAtUtc"/>.</summary>
public sealed record OperatorPlanChangeProposed(Guid ProposalId, DateTime ExpiresAtUtc);

/// <summary>
/// Valida motivo y token (vigente y del mismo estado) y guarda la PROPUESTA (PW-05, D-20): no cobra ni cambia el plan.
/// Un administrador de la oficina la aprueba en el CRM y recién entonces corre el mismo comando de la oficina. Se avisa
/// a la oficina por el canal de estado de la suscripción, después de guardar.
/// </summary>
public static class ChangePlanByOperatorHandler
{
    public static async Task<Result<OperatorPlanChangeProposed>> Handle(
        ChangePlanByOperatorCommand command,
        OperatorPlanChangePreviewer previewer,
        IOperatorPlanChangeProposalRepository proposals,
        ISubscriptionRepository subscriptions,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        ICorrelationContext correlation,
        CancellationToken ct
    )
    {
        var reason = PlatformReason.Create(command.Reason);
        if (reason.IsFailure)
            return Result.Failure<OperatorPlanChangeProposed>(reason.Error);
        if (string.IsNullOrWhiteSpace(command.PreviewToken))
            return Result.Failure<OperatorPlanChangeProposed>(PlanChangePreviewErrors.Required);
        if (!PlanChangePreviewToken.TryReadExpiry(command.PreviewToken, out var expiresAtUtc))
            return Result.Failure<OperatorPlanChangeProposed>(PlanChangePreviewErrors.Stale);

        var nowUtc = DateTime.UtcNow;
        if (PlanChangePreviewToken.IsExpired(expiresAtUtc, nowUtc))
            return Result.Failure<OperatorPlanChangeProposed>(PlanChangePreviewErrors.Expired);

        var preview = await previewer.PreviewAsync(
            command.TenantId,
            command.PlanCode,
            command.BillingCycle,
            nowUtc,
            ct,
            expiresAtUtc
        );
        if (preview.IsFailure)
            return Result.Failure<OperatorPlanChangeProposed>(preview.Error);
        if (!CatalogConfirmation.Matches(preview.Value.PreviewToken, command.PreviewToken))
            return Result.Failure<OperatorPlanChangeProposed>(PlanChangePreviewErrors.Stale);
        var change = preview.Value.Change;
        if (change.Blocked)
            return Result.Failure<OperatorPlanChangeProposed>(
                new Error(
                    change.BlockedReason ?? "Subscription.PlanChangeBlocked",
                    change.BlockedMessage ?? "The office does not fit in the target plan."
                )
            );
        if (change.Direction == "None")
            return Result.Failure<OperatorPlanChangeProposed>(
                new Error("Subscription.PlanUnchanged", "The office is already on this plan and billing cycle.")
            );

        var subscription = await subscriptions.GetByTenantIdAsync(command.TenantId, ct);
        if (subscription is null)
            return Result.Failure<OperatorPlanChangeProposed>(
                new Error("Subscription.NotFound", "Subscription does not exist.")
            );

        // Una sola propuesta abierta por oficina: la nueva reemplaza a la anterior.
        foreach (var pending in await proposals.ListPendingAsync(command.TenantId, ct))
            pending.Supersede(nowUtc);

        var proposed = OperatorPlanChangeProposal.Propose(
            command.TenantId,
            change.ToPlanCode,
            change.ToPlanName,
            change.BillingCycle,
            change.Direction,
            change.AmountCents,
            change.Currency,
            change.ChargedNow,
            change.EffectiveAtUtc,
            reason.Value.Value,
            command.OperatorUserId,
            nowUtc
        );
        if (proposed.IsFailure)
            return Result.Failure<OperatorPlanChangeProposed>(proposed.Error);
        var proposal = proposed.Value;

        var operatorAudit = SubscriptionOperatorAudit.Build(
            command.Operator,
            SubscriptionOperatorAudit.PlanChangeProposedByOperator,
            SubscriptionOperatorAudit.SubscriptionResource,
            subscription.Id.ToString(),
            targetTenantId: command.TenantId,
            after: new
            {
                proposalId = proposal.Id,
                fromPlanCode = subscription.PlanCode,
                toPlanCode = proposal.PlanCode,
                billingCycle = proposal.BillingCycle,
                direction = proposal.Direction,
                amountCents = proposal.AmountCents,
                expiresAtUtc = proposal.ExpiresAtUtc,
            },
            reason: reason.Value.Value
        );
        if (operatorAudit.IsFailure)
            return Result.Failure<OperatorPlanChangeProposed>(operatorAudit.Error);

        await proposals.AddAsync(proposal, ct);
        await unitOfWork.SaveChangesAsync(ct);

        await bus.PublishAsync(Notice(subscription, proposal, correlation.CorrelationId));
        await SubscriptionOperatorAudit.PublishAsync(bus, operatorAudit.Value);
        return Result.Success(new OperatorPlanChangeProposed(proposal.Id, proposal.ExpiresAtUtc));
    }

    // Aviso a la oficina por el canal de estado (no es una transición): plan, monto y plazo para aprobar.
    private static TenantSubscriptionStatusChangedIntegrationEvent Notice(
        TenantSubscription subscription,
        OperatorPlanChangeProposal proposal,
        string correlationId
    ) =>
        new()
        {
            TenantId = subscription.TenantId,
            TenantSubscriptionId = subscription.Id,
            Status = subscription.Status.ToString(),
            PreviousStatus = subscription.Status.ToString(),
            Reason = nameof(SubscriptionChangeReason.OperatorPlanChangeProposed),
            ActorUserId = proposal.ProposedByUserId,
            CorrelationId = correlationId,
            ItemDescription = proposal.PlanName,
            Amount = (proposal.AmountCents / 100m).ToString("F2", CultureInfo.InvariantCulture),
            Cadence = proposal.BillingCycle == "Yearly" ? "year" : "month",
            AccessEndsAtUtc = proposal.ExpiresAtUtc,
        };
}
