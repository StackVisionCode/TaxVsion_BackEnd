using BuildingBlocks.Common;
using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using TaxVision.Subscription.Application.Abstractions;
using TaxVision.Subscription.Application.Common;
using TaxVision.Subscription.Application.Platform;
using TaxVision.Subscription.Domain.Settings;
using TaxVision.Subscription.Domain.Subscriptions;
using Wolverine;

namespace TaxVision.Subscription.Application.Subscriptions.Discounts;

/// <summary>
/// El PlatformAdmin da un descuento a una oficina (retención o acuerdo), sin código. Exige motivo. Por encima del tope
/// de ventas solo con <c>platform.pricing.publish</c> (<paramref name="CanExceedSalesDiscountCap"/>).
/// </summary>
public sealed record GrantSubscriptionDiscountCommand(
    Guid TenantId,
    int? PercentBasisPoints,
    long? AmountCents,
    string? Currency,
    DiscountDuration Duration,
    int? DurationMonths,
    DiscountAppliesTo AppliesTo,
    string Reason,
    bool Replace,
    Guid ActorUserId,
    bool CanExceedSalesDiscountCap = false,
    PlatformOperatorStamp? Operator = null
);

/// <summary>El PlatformAdmin termina el descuento vigente de una oficina.</summary>
public sealed record EndSubscriptionDiscountCommand(
    Guid TenantId,
    string Reason,
    Guid ActorUserId,
    PlatformOperatorStamp? Operator = null
);

/// <summary>El descuento vigente de una oficina; null si no tiene.</summary>
public sealed record GetSubscriptionDiscountQuery(Guid TenantId);

public sealed record SubscriptionDiscountView(
    DiscountSource Source,
    int? PercentBasisPoints,
    long? AmountCents,
    string? Currency,
    DiscountDuration Duration,
    int? Months,
    DiscountAppliesTo AppliesTo,
    string? PlanCode,
    DateTime StartsAtUtc,
    DateTime? EndsAtUtc,
    string? Reason
)
{
    public static SubscriptionDiscountView From(SubscriptionDiscount discount) =>
        new(
            discount.Source,
            discount.PercentBasisPoints,
            discount.AmountCents,
            discount.Currency,
            discount.Duration,
            discount.Months,
            discount.AppliesTo,
            discount.PlanCode,
            discount.StartsAtUtc,
            discount.EndsAtUtc,
            discount.Reason
        );
}

public static class GrantSubscriptionDiscountHandler
{
    public static async Task<Result<SubscriptionDiscountView>> Handle(
        GrantSubscriptionDiscountCommand command,
        ISubscriptionRepository subscriptions,
        IPlatformCommercialSettingsRepository commercialSettings,
        IPlanRepository plans,
        IUnitOfWork unitOfWork,
        ISubscriptionAuditLogWriter audit,
        ICorrelationContext correlation,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var subscription = await subscriptions.GetWithFullHistoryAsync(command.TenantId, ct);
        if (subscription is null)
            return Result.Failure<SubscriptionDiscountView>(
                new Error("Subscription.NotFound", "Subscription does not exist.")
            );

        var nowUtc = DateTime.UtcNow;
        // "Once" cubre el próximo cobro de la base: la renovación que viene.
        var startsAtUtc =
            command.Duration == DiscountDuration.Once
                ? subscription.NextRenewalAtUtc ?? subscription.CurrentPeriodEndUtc
                : nowUtc;
        var terms = SubscriptionDiscountTerms.Create(
            DiscountSource.Admin,
            codeDefinitionId: null,
            command.PercentBasisPoints,
            command.AmountCents,
            command.Currency,
            command.Duration,
            command.DurationMonths,
            command.AppliesTo,
            planCode: null,
            command.Reason,
            startsAtUtc
        );
        if (terms.IsFailure)
            return Result.Failure<SubscriptionDiscountView>(terms.Error);

        // Tope de ventas desde la base; el monto fijo se mide contra el precio base de la oficina.
        var settings = await commercialSettings.GetAsync(ct) ?? PlatformCommercialSettings.Seed(nowUtc);
        var basePrice = terms.Value.AmountCents is null ? null : await BasePriceAsync(subscription, plans, ct);
        var withinCap = settings.EnsureSalesDiscountAllowed(
            terms.Value.EquivalentBasisPoints(basePrice?.AmountCents, basePrice?.Currency),
            command.CanExceedSalesDiscountCap
        );
        if (withinCap.IsFailure)
            return Result.Failure<SubscriptionDiscountView>(withinCap.Error);

        var granted = subscription.GrantDiscount(terms.Value, command.Replace, command.ActorUserId, nowUtc);
        if (granted.IsFailure)
            return Result.Failure<SubscriptionDiscountView>(granted.Error);

        var view = SubscriptionDiscountView.From(granted.Value);
        await AuditEntryFactory.AppendAsync(
            audit,
            command.TenantId,
            "TenantSubscription",
            subscription.Id,
            "TenantSubscription.DiscountGranted",
            command.ActorUserId,
            correlation.CorrelationId,
            before: (object?)null,
            after: view,
            terms.Value.Reason,
            nowUtc,
            ct
        );
        var operatorAudit = SubscriptionOperatorAudit.Build(
            command.Operator,
            SubscriptionOperatorAudit.DiscountGranted,
            SubscriptionOperatorAudit.SubscriptionResource,
            subscription.Id.ToString(),
            targetTenantId: command.TenantId,
            after: new
            {
                percentBasisPoints = view.PercentBasisPoints,
                amountCents = view.AmountCents,
                duration = view.Duration.ToString(),
            },
            reason: command.Reason
        );
        if (operatorAudit.IsFailure)
            return Result.Failure<SubscriptionDiscountView>(operatorAudit.Error);

        await unitOfWork.SaveChangesAsync(ct);
        await SubscriptionOperatorAudit.PublishAsync(bus, operatorAudit.Value);
        return Result.Success(view);
    }

    private static async Task<(long AmountCents, string Currency)?> BasePriceAsync(
        TenantSubscription subscription,
        IPlanRepository plans,
        CancellationToken ct
    )
    {
        var version = PlanPricing.FindVersion(
            await plans.GetByIdAsync(subscription.PlanId, ct),
            subscription.PlanVersionId
        );
        return version is null ? null : PlanPricing.ResolveBaseSubscriptionPrice(version, subscription.BillingCycle);
    }
}

public static class EndSubscriptionDiscountHandler
{
    public static async Task<Result> Handle(
        EndSubscriptionDiscountCommand command,
        ISubscriptionRepository subscriptions,
        IUnitOfWork unitOfWork,
        ISubscriptionAuditLogWriter audit,
        ICorrelationContext correlation,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var subscription = await subscriptions.GetWithFullHistoryAsync(command.TenantId, ct);
        if (subscription is null)
            return Result.Failure(new Error("Subscription.NotFound", "Subscription does not exist."));

        var nowUtc = DateTime.UtcNow;
        var before = subscription.ActiveDiscount(nowUtc) is { } current ? SubscriptionDiscountView.From(current) : null;
        var ended = subscription.EndDiscount(command.Reason, command.ActorUserId, nowUtc);
        if (ended.IsFailure)
            return ended;

        await AuditEntryFactory.AppendAsync(
            audit,
            command.TenantId,
            "TenantSubscription",
            subscription.Id,
            "TenantSubscription.DiscountEnded",
            command.ActorUserId,
            correlation.CorrelationId,
            before,
            after: (object?)null,
            command.Reason.Trim(),
            nowUtc,
            ct
        );
        var operatorAudit = SubscriptionOperatorAudit.Build(
            command.Operator,
            SubscriptionOperatorAudit.DiscountEnded,
            SubscriptionOperatorAudit.SubscriptionResource,
            subscription.Id.ToString(),
            targetTenantId: command.TenantId,
            after: new { ended = true },
            reason: command.Reason
        );
        if (operatorAudit.IsFailure)
            return operatorAudit;

        await unitOfWork.SaveChangesAsync(ct);
        await SubscriptionOperatorAudit.PublishAsync(bus, operatorAudit.Value);
        return Result.Success();
    }
}

public static class GetSubscriptionDiscountHandler
{
    public static async Task<Result<SubscriptionDiscountView?>> Handle(
        GetSubscriptionDiscountQuery query,
        ISubscriptionRepository subscriptions,
        CancellationToken ct
    )
    {
        var subscription = await subscriptions.GetWithFullHistoryAsync(query.TenantId, ct);
        if (subscription is null)
            return Result.Failure<SubscriptionDiscountView?>(
                new Error("Subscription.NotFound", "Subscription does not exist.")
            );

        return Result.Success(
            subscription.ActiveDiscount(DateTime.UtcNow) is { } discount
                ? SubscriptionDiscountView.From(discount)
                : null
        );
    }
}
