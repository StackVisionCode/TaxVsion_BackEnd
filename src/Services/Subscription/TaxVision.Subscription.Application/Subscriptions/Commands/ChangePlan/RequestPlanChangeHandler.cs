using BuildingBlocks.Common;
using BuildingBlocks.Messaging.SubscriptionIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using Microsoft.Extensions.Logging;
using TaxVision.Subscription.Application.Abstractions;
using TaxVision.Subscription.Application.Common;
using TaxVision.Subscription.Application.Platform;
using TaxVision.Subscription.Domain.Plans;
using TaxVision.Subscription.Domain.Subscriptions;
using Wolverine;

namespace TaxVision.Subscription.Application.Subscriptions.Commands.ChangePlan;

/// <summary>Paso 1 de SUB-7: confirma el cambio pedido antes de llamar a PaymentApp.</summary>
public sealed record RequestPlanChangeCommand(ChangePlanCommand Request)
{
    public Guid TenantId => Request.TenantId;
}

/// <summary><paramref name="HostedCheckout"/> viene si el upgrade se cobra por redirect: falta crear la sesión.</summary>
public sealed record PlanChangeRequested(
    ChangePlanResult Outcome,
    PlanChangeCheckoutClientRequest? HostedCheckout = null
);

/// <summary>
/// Sin prorrateo, sin diferencia de precio, sin cálculo por días restantes. La dirección del
/// cambio se decide comparando el precio COMPLETO del plan destino contra el precio COMPLETO
/// del plan actual (mismo criterio simple para cualquier combinación de plan/ciclo):
/// <list type="bullet">
/// <item>Upgrade (destino más caro): cobra el precio completo del plan nuevo antes de
/// aplicarlo — ver <see cref="TenantSubscription.RequestUpgrade"/>.</item>
/// <item>Downgrade (destino igual o más barato): se agenda para el fin del período actual,
/// sin cobrar nada — ver <see cref="TenantSubscription.RequestDowngrade"/>.</item>
/// </list>
/// </summary>
public static class RequestPlanChangeHandler
{
    public static async Task<Result<PlanChangeRequested>> Handle(
        RequestPlanChangeCommand request,
        ISubscriptionRepository subscriptions,
        IPlanRepository plans,
        ISubscriptionSeatRepository seats,
        PlanChangeFitCheck fitCheck,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        ICorrelationContext correlation,
        ISubscriptionAuditLogWriter audit,
        ILogger<TenantSubscription> logger,
        ITenantAddOnRepository addOns,
        IAddOnDefinitionRepository addOnDefinitions,
        ISeatPricingRepository seatPricing,
        CancellationToken ct
    )
    {
        var command = request.Request;
        var subscription = await subscriptions.GetByTenantIdAsync(command.TenantId, ct);
        if (subscription is null)
            return Result.Failure<PlanChangeRequested>(
                new Error("Subscription.NotFound", "Subscription does not exist.")
            );

        var resolved = await PlanChangeResolver.ResolveAsync(
            subscription,
            command.PlanCode,
            command.BillingCycle,
            plans,
            ct
        );
        if (resolved.IsFailure)
            return Result.Failure<PlanChangeRequested>(resolved.Error);

        var change = resolved.Value;
        if (change.Direction == PlanChangeDirection.None)
            return Result.Success(
                new PlanChangeRequested(new ChangePlanResult(AwaitingPayment: false, PlanChangeRequestId: null))
            );

        var plan = change.Plan;
        var planVersion = change.PlanVersion;
        var requestedCycle = change.RequestedCycle;
        var targetPrice = (AmountCents: change.TargetAmountCents, Currency: change.Currency);

        var nowUtc = DateTime.UtcNow;
        var previousPlanCode = subscription.PlanCode;
        var isUpgrade = change.Direction == PlanChangeDirection.Upgrade;

        // V2-F6-L05: si lo pide un operador, su registro se arma antes de tocar el agregado y sale después de guardar.
        var operatorAudit = SubscriptionOperatorAudit.Build(
            command.Operator,
            SubscriptionOperatorAudit.PlanChangedByOperator,
            SubscriptionOperatorAudit.SubscriptionResource,
            subscription.Id.ToString(),
            targetTenantId: command.TenantId,
            after: new
            {
                fromPlanCode = previousPlanCode,
                toPlanCode = plan.Code.Value,
                billingCycle = change.EffectiveCycle.ToString(),
                direction = change.Direction.ToString(),
            },
            reason: command.OperatorReason
        );
        if (operatorAudit.IsFailure)
            return Result.Failure<PlanChangeRequested>(operatorAudit.Error);

        if (isUpgrade)
        {
            // Plan y, si cambia el ciclo, cada extra al precio vigente del ciclo nuevo: un solo cobro (C2).
            var quote = await PlanChangeQuote.BuildAsync(
                subscription,
                change,
                addOns,
                addOnDefinitions,
                seats,
                seatPricing,
                ct
            );
            if (quote.Blocked is not null)
                return Result.Failure<PlanChangeRequested>(quote.Blocked);

            var chargeToken = Guid.NewGuid();
            var paymentIdempotencyKey = IdempotencyKeyFactory.PlanChangeCharge(chargeToken);

            var upgradeResult = subscription.RequestUpgrade(
                plan,
                planVersion,
                requestedCycle,
                quote.TotalCents,
                targetPrice.Currency,
                paymentIdempotencyKey,
                command.RequestedByUserId,
                nowUtc,
                command.WantsHostedCheckout,
                quote.Lines,
                quote.Discount
            );
            if (upgradeResult.IsFailure)
                return Result.Failure<PlanChangeRequested>(upgradeResult.Error);

            await unitOfWork.SaveChangesAsync(ct);

            var awaitingPayment = subscription.PlanChangeRequests.First(r =>
                r.Status == PlanChangeRequestStatus.AwaitingPayment
            );

            await AuditEntryFactory.AppendAsync(
                audit,
                command.TenantId,
                "TenantSubscription",
                subscription.Id,
                "TenantSubscription.PlanUpgradeAwaitingPayment",
                command.RequestedByUserId,
                correlation.CorrelationId,
                before: new { PlanCode = previousPlanCode },
                after: new
                {
                    PlanCode = previousPlanCode,
                    PendingPlanCode = plan.Code.Value,
                    awaitingPayment.ChargeAmountCents,
                    awaitingPayment.ChargeCurrency,
                },
                reason: command.OperatorReason,
                nowUtc,
                ct
            );

            // Los datos del descuento no se guardan en el pedido: viajan desde la cotización de este mismo cambio.
            var discountTerms = awaitingPayment.DiscountAmountCents is > 0 ? quote.Discount?.Terms : null;
            var chargeLines = await ChargeLinesAsync(
                awaitingPayment,
                subscription,
                change,
                addOnDefinitions,
                nowUtc,
                ct
            );

            // Dos formas de cobrar el MISMO request: por redirect (única opción sin método en archivo) o
            // off-session. Las dos terminan en SubscriptionPlanChangePaymentSucceeded/Failed.
            PlanChangeCheckoutClientRequest? hostedCheckout = null;
            if (command.WantsHostedCheckout)
            {
                hostedCheckout = new PlanChangeCheckoutClientRequest(
                    command.TenantId,
                    awaitingPayment.Id,
                    awaitingPayment.ChargeAmountCents,
                    awaitingPayment.ChargeCurrency,
                    command.PayerEmail!,
                    command.SuccessUrl!,
                    command.CancelUrl!,
                    awaitingPayment.PaymentIdempotencyKey,
                    "Stripe",
                    "Card",
                    chargeLines,
                    PlanChangeQuote.IsCycleSwitch(subscription, change)
                        ? $"Switch to {(change.EffectiveCycle == TaxVision.Subscription.Domain.ValueObjects.BillingCycle.Yearly ? "yearly" : "monthly")} billing"
                        : null,
                    awaitingPayment.DiscountAmountCents,
                    awaitingPayment.DiscountSource,
                    awaitingPayment.DiscountLabel,
                    discountTerms
                );
            }
            else
            {
                await bus.PublishAsync(
                    new SubscriptionPlanChangeDueIntegrationEvent
                    {
                        TenantId = command.TenantId,
                        CorrelationId = correlation.CorrelationId,
                        TenantSubscriptionId = subscription.Id,
                        PlanChangeRequestId = awaitingPayment.Id,
                        TargetPlanId = plan.Id,
                        IdempotencyKey = awaitingPayment.PaymentIdempotencyKey,
                        TargetPlanPrice = awaitingPayment.ChargeAmountCents,
                        Currency = awaitingPayment.ChargeCurrency,
                        RequestedByUserId = awaitingPayment.RequestedByUserId,
                        Lines = chargeLines,
                        ConceptDisplayName = PlanChangeQuote.IsCycleSwitch(subscription, change)
                            ? $"Switch to {(change.EffectiveCycle == TaxVision.Subscription.Domain.ValueObjects.BillingCycle.Yearly ? "yearly" : "monthly")} billing"
                            : null,
                        DiscountAmountCents = awaitingPayment.DiscountAmountCents,
                        DiscountSource = awaitingPayment.DiscountSource,
                        DiscountLabel = awaitingPayment.DiscountLabel,
                        DiscountTerms = discountTerms,
                    }
                );
            }

            await SubscriptionOperatorAudit.PublishAsync(bus, operatorAudit.Value);

            logger.LogInformation(
                "Tenant {TenantId} requested an upgrade to {PlanCode}; full price charge of {AmountCents} {Currency} in flight (requested by {UserId}).",
                command.TenantId,
                plan.Code.Value,
                awaitingPayment.ChargeAmountCents,
                awaitingPayment.ChargeCurrency,
                command.RequestedByUserId
            );
            return Result.Success(
                new PlanChangeRequested(new ChangePlanResult(AwaitingPayment: true, awaitingPayment.Id), hostedCheckout)
            );
        }

        // Downgrade (o mismo precio): nunca cobra, nunca prorratea — se agenda para el fin del
        // período actual y sigue disfrutando el plan actual hasta la próxima renovación.
        // Antes hay que ver si la oficina entra: bajar de plan con más gente de la que el plan admite
        // dejaría a esos usuarios fuera al aplicarse.
        var fit = await fitCheck.MeasureAsync(
            subscription,
            change,
            await seats.GetByTenantIdAsync(command.TenantId, ct),
            ct
        );
        var fits = fit.Ensure();
        if (fits.IsFailure)
            return Result.Failure<PlanChangeRequested>(fits.Error);

        var downgradeResult = subscription.RequestDowngrade(
            plan,
            planVersion,
            requestedCycle,
            command.RequestedByUserId,
            nowUtc
        );
        if (downgradeResult.IsFailure)
            return Result.Failure<PlanChangeRequested>(downgradeResult.Error);

        await unitOfWork.SaveChangesAsync(ct);

        await AuditEntryFactory.AppendAsync(
            audit,
            command.TenantId,
            "TenantSubscription",
            subscription.Id,
            "TenantSubscription.PlanDowngradeScheduled",
            command.RequestedByUserId,
            correlation.CorrelationId,
            before: new { PlanCode = previousPlanCode },
            after: new
            {
                PlanCode = previousPlanCode,
                PendingPlanCode = plan.Code.Value,
                EffectiveAtUtc = subscription.CurrentPeriodEndUtc,
            },
            reason: command.OperatorReason,
            nowUtc,
            ct
        );
        await SubscriptionOperatorAudit.PublishAsync(bus, operatorAudit.Value);

        logger.LogInformation(
            "Tenant {TenantId} scheduled a downgrade to {PlanCode}, effective at end of period (requested by {UserId}).",
            command.TenantId,
            plan.Code.Value,
            command.RequestedByUserId
        );
        return Result.Success(
            new PlanChangeRequested(new ChangePlanResult(AwaitingPayment: false, PlanChangeRequestId: null))
        );
    }

    // PRC-03: el recibo nombra cada cosa (el add-on por su nombre comercial) con el ciclo nuevo y su período.
    private static async Task<
        IReadOnlyList<BuildingBlocks.Messaging.PaymentAppIntegrationEvents.SaaSChargeLine>
    > ChargeLinesAsync(
        PlanChangeRequest request,
        TenantSubscription subscription,
        PlanChangeResolution change,
        IAddOnDefinitionRepository addOnDefinitions,
        DateTime nowUtc,
        CancellationToken ct
    )
    {
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        var namesEs = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (
            var code in request.Lines.Where(l => l.Kind == PlanChangeLineKind.AddOn).Select(l => l.Code).Distinct()
        )
        {
            if (await addOnDefinitions.GetByCodeAsync(code, ct) is not { } definition)
                continue;
            names[code] = definition.Name;
            if (definition.Labels?.EsName is { } spanish)
                namesEs[code] = spanish;
        }

        return PlanChangeChargeLines.Of(
            request.Lines,
            subscription.Id,
            change.Plan.Name,
            names,
            change.EffectiveCycle,
            nowUtc,
            change.Plan.Labels?.EsName,
            namesEs
        );
    }
}
