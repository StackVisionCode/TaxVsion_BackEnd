using BuildingBlocks.Jobs;
using BuildingBlocks.Messaging.SubscriptionIntegrationEvents;
using BuildingBlocks.Results;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using TaxVision.Subscription.Application.Abstractions;
using TaxVision.Subscription.Application.AddOns;
using TaxVision.Subscription.Application.Common;
using TaxVision.Subscription.Application.Entitlements.Commands.RecalculateEntitlements;
using TaxVision.Subscription.Application.Subscriptions;
using TaxVision.Subscription.Application.Subscriptions.Renewals;
using TaxVision.Subscription.Domain.AddOns;
using TaxVision.Subscription.Domain.Seats;
using TaxVision.Subscription.Domain.Subscriptions;
using TaxVision.Subscription.Domain.ValueObjects;
using TaxVision.Subscription.Infrastructure.Persistence;

namespace TaxVision.Subscription.Infrastructure.Scheduling;

/// <summary>Publica el intent de cobro cuando la suscripción base de un tenant llega a
/// NextRenewalAtUtc. No renueva seats ni add-ons. Si hay un downgrade agendado
/// (<see cref="PendingDowngrade"/>) para esta suscripción, lo aplica ANTES de resolver el
/// precio — así la renovación cobra normalmente el precio del plan nuevo, sin ningún job
/// separado ni prorrateo.</summary>
public sealed class TenantSubscriptionRenewalJob(
    IServiceScopeFactory scopeFactory,
    IDistributedLockFactory lockFactory,
    ILogger<TenantSubscriptionRenewalJob> logger
) : PeriodicSubscriptionJob(scopeFactory, lockFactory, logger, TimeSpan.FromHours(1), TimeSpan.FromMinutes(30))
{
    private const int BatchSize = 200;

    protected override string JobName => "tenant-subscription-renewal";

    protected override async Task RunOnceAsync(IServiceProvider services, CancellationToken ct)
    {
        var subscriptions = services.GetRequiredService<ISubscriptionRepository>();
        var logger = services.GetRequiredService<ILogger<TenantSubscriptionRenewalJob>>();

        var nowUtc = DateTime.UtcNow;
        var due = await subscriptions.GetDueForRenewalAsync(nowUtc, BatchSize, ct);
        if (due.Count == 0)
            return;

        // El job es el origen de la traza: un id por pasada, para seguir junto todo lo que publique.
        var correlationId = Guid.NewGuid().ToString("N");
        await RenewAsync([.. due.Select(subscription => subscription.TenantId)], nowUtc, correlationId, ct);
        logger.LogInformation("TenantSubscriptionRenewalJob processed {Count} due subscription(s).", due.Count);
    }

    internal Task<JobBatchSummary> RenewAsync(
        IReadOnlyList<Guid> tenantIds,
        DateTime nowUtc,
        string correlationId,
        CancellationToken ct
    ) =>
        RunUnitsAsync(
            tenantIds,
            (tenantId, unit, token) => RenewOneAsync(unit, tenantId, nowUtc, correlationId, token),
            ct
        );

    // Una unidad por suscripción: downgrade agendado, renovación en Processing y SubscriptionRenewalDue (el cobro)
    // se confirman juntos. Si el precio no se resuelve, se confirma solo el downgrade.
    private static async Task<bool> RenewOneAsync(
        JobUnitContext<SubscriptionDbContext> unit,
        Guid tenantId,
        DateTime nowUtc,
        string correlationId,
        CancellationToken ct
    )
    {
        unit.UseTenant(tenantId);
        var logger = unit.Services.GetRequiredService<ILogger<TenantSubscriptionRenewalJob>>();
        var plans = unit.Services.GetRequiredService<IPlanRepository>();
        var subscription = await unit
            .Services.GetRequiredService<ISubscriptionRepository>()
            .GetByTenantIdAsync(tenantId, ct);
        if (subscription is null || subscription.Status != SubscriptionStatus.Active || subscription.IsBillingHeld)
            return false;

        // Cancelación programada: llegó el fin del período, así que en vez de renovar se expira. Va
        // primero — no tiene sentido aplicar un downgrade ni resolver un precio de algo que termina acá.
        if (subscription.CancelAtPeriodEnd)
            return await ExpireScheduledCancellationAsync(unit, subscription, logger, nowUtc);

        var downgraded = await ApplyPendingDowngradeIfAnyAsync(
            unit,
            subscription,
            plans,
            logger,
            correlationId,
            nowUtc,
            ct
        );

        // D11: la edición agendada por una migración entra en esta renovación y se cobra a su precio.
        subscription.ApplyScheduledVersionChangeIfDue(nowUtc);

        var plan = await plans.GetByIdAsync(subscription.PlanId, ct);
        var planVersion = PlanPricing.FindVersion(plan, subscription.PlanVersionId);
        var price = planVersion is null
            ? null
            : PlanPricing.ResolveBaseSubscriptionPrice(planVersion, subscription.BillingCycle);
        if (price is null)
        {
            logger.LogWarning(
                "Could not resolve a price tier for subscription {SubscriptionId} (plan {PlanId}, version {PlanVersionId}, cycle {BillingCycle}); skipping renewal intent.",
                subscription.Id,
                subscription.PlanId,
                subscription.PlanVersionId,
                subscription.BillingCycle
            );
            return downgraded;
        }

        var idempotencyKey = IdempotencyKeyFactory.SubscriptionRenewalFor(subscription);
        var result = subscription.BeginRenewal(idempotencyKey, actorUserId: Guid.Empty, nowUtc);
        if (result.IsFailure)
        {
            logger.LogWarning(
                "Could not begin renewal for subscription {SubscriptionId}: {Code}.",
                subscription.Id,
                result.Error.Code
            );
            return downgraded;
        }

        // El cobro de la renovación lleva el descuento vigente con fecha de inicio del período nuevo.
        var charge = DiscountedCharge.For(
            subscription,
            DiscountChargeKind.Base,
            price.Value.AmountCents,
            price.Value.Currency,
            subscription.CurrentPeriodEndUtc
        );
        // D-D: los asientos y add-ons que vencen con el plan van en el mismo cobro, una línea cada uno.
        var extras = await BeginBundledExtrasAsync(unit, subscription, idempotencyKey, nowUtc, ct);
        var discountCents = (charge.DiscountCents ?? 0) + extras.DiscountCents;
        await unit.PublishAsync(
            new SubscriptionRenewalDueIntegrationEvent
            {
                TenantId = subscription.TenantId,
                CorrelationId = correlationId,
                TenantSubscriptionId = subscription.Id,
                PlanCode = subscription.PlanCode,
                PeriodStartUtc = subscription.CurrentPeriodEndUtc,
                PeriodEndUtc = subscription.BillingCycle.CalculateNext(subscription.CurrentPeriodEndUtc),
                IdempotencyKey = idempotencyKey,
                AmountCents = charge.NetCents + extras.NetCents,
                Currency = price.Value.Currency,
                DiscountAmountCents = discountCents > 0 ? discountCents : null,
                DiscountSource = charge.Source ?? extras.DiscountSource,
                DiscountLabel = charge.Source is null ? extras.DiscountLabel : charge.Label,
                DiscountTerms = charge.Source is null ? extras.DiscountTerms : charge.Terms,
                // PRC-03: el plan va siempre como línea, con su nombre comercial, ciclo y período (también solo).
                Lines = RenewalBundle.LinesWithPlan(
                    subscription,
                    plan?.Name,
                    price.Value.AmountCents,
                    charge.DiscountCents,
                    extras,
                    plan?.Labels?.EsName
                ),
            }
        );
        return true;
    }

    private static async Task<RenewalBundleExtras> BeginBundledExtrasAsync(
        JobUnitContext<SubscriptionDbContext> unit,
        TenantSubscription subscription,
        string planKey,
        DateTime nowUtc,
        CancellationToken ct
    )
    {
        var seats = await unit
            .Services.GetRequiredService<ISubscriptionSeatRepository>()
            .GetByTenantIdForUpdateAsync(subscription.TenantId, ct);
        var addOns = await unit
            .Services.GetRequiredService<ITenantAddOnRepository>()
            .GetByTenantIdForUpdateAsync(subscription.TenantId, ct);
        var definitions = unit.Services.GetRequiredService<IAddOnDefinitionRepository>();
        var names = new Dictionary<string, string>();
        var namesEs = new Dictionary<string, string>();
        foreach (
            var code in addOns.Where(a => RenewalBundle.Includes(subscription, a)).Select(a => a.AddOnCode).Distinct()
        )
        {
            if (await definitions.GetByCodeAsync(code, ct) is not { } definition)
                continue;
            names[code] = definition.Name;
            if (definition.Labels?.EsName is { } spanish)
                namesEs[code] = spanish;
        }

        return RenewalBundle.Begin(subscription, planKey, seats, addOns, names, nowUtc, namesEs);
    }

    /// <summary>El tenant canceló y el período ya terminó: expira y recalcula el acceso; el aviso CancellationEnded
    /// sale del evento de dominio. Los seats y add-ons terminan solos con la base — sus jobs miran el estado.</summary>
    private static async Task<bool> ExpireScheduledCancellationAsync(
        JobUnitContext<SubscriptionDbContext> unit,
        TenantSubscription subscription,
        ILogger logger,
        DateTime nowUtc
    )
    {
        var expired = subscription.ExpireAfterScheduledCancellation(actorUserId: Guid.Empty, nowUtc);
        if (expired.IsFailure)
        {
            logger.LogWarning(
                "Could not expire the scheduled cancellation of tenant {TenantId}: {Code}.",
                subscription.TenantId,
                expired.Error.Code
            );
            return false;
        }

        await unit.PublishAsync(new RecalculateEntitlementsCommand(subscription.TenantId));
        logger.LogInformation(
            "Subscription of tenant {TenantId} expired at the end of its period after a scheduled cancellation.",
            subscription.TenantId
        );
        return true;
    }

    private static async Task<bool> ApplyPendingDowngradeIfAnyAsync(
        JobUnitContext<SubscriptionDbContext> unit,
        TenantSubscription subscription,
        IPlanRepository plans,
        ILogger logger,
        string correlationId,
        DateTime nowUtc,
        CancellationToken ct
    )
    {
        var pendingDowngrade = subscription.PendingDowngrades.FirstOrDefault(d =>
            d.Status == PendingDowngradeStatus.Scheduled
        );
        if (pendingDowngrade is null)
            return false;

        var toPlan = await plans.GetByIdAsync(pendingDowngrade.ToPlanId, ct);
        var toPlanVersion = toPlan?.Versions.FirstOrDefault(v => v.Id == pendingDowngrade.ToPlanVersionId);
        if (toPlan is null || toPlanVersion is null)
        {
            logger.LogWarning(
                "Could not apply pending downgrade {Id} for subscription {SubscriptionId}: target plan/version no longer exists.",
                pendingDowngrade.Id,
                subscription.Id
            );
            return false;
        }

        var previousCycle = subscription.BillingCycle;
        var applyResult = subscription.ApplyPendingDowngrade(
            pendingDowngrade.Id,
            toPlan,
            toPlanVersion,
            actorUserId: Guid.Empty,
            nowUtc
        );
        if (applyResult.IsFailure)
        {
            logger.LogWarning(
                "Could not apply pending downgrade {Id} for subscription {SubscriptionId}: {Code}.",
                pendingDowngrade.Id,
                subscription.Id,
                applyResult.Error.Code
            );
            return false;
        }

        if (subscription.BillingCycle != previousCycle)
            await RepriceExtrasForNewCycleAsync(unit, subscription, logger, nowUtc, ct);

        // Absorción: si el plan destino ya cubre el módulo del add-on, cancelarlo (sin doble cobro).
        await AddOnAbsorptionService.AbsorbCoveredByPlanAsync(
            subscription.TenantId,
            toPlanVersion,
            unit.Services.GetRequiredService<ITenantAddOnRepository>(),
            unit.Services.GetRequiredService<IAddOnDefinitionRepository>(),
            unit.Outbox,
            unit.Services.GetRequiredService<ISubscriptionMetrics>(),
            correlationId,
            actorUserId: Guid.Empty,
            nowUtc,
            logger,
            ct
        );
        // D-61: el add-on cuyo requisito el plan nuevo ya no da se cancela al final de su período, con aviso.
        await AddOnPrerequisiteReview.CancelUnsupportedAsync(
            subscription.TenantId,
            toPlanVersion,
            unit.Services.GetRequiredService<ITenantAddOnRepository>(),
            unit.Services.GetRequiredService<IAddOnDefinitionRepository>(),
            unit.Services.GetRequiredService<IModuleRepository>(),
            unit.Services.GetRequiredService<ITenantEntitlementOverrideRepository>(),
            unit.Outbox,
            correlationId,
            actorUserId: Guid.Empty,
            nowUtc,
            logger,
            ct
        );

        await unit.PublishAsync(new RecalculateEntitlementsCommand(subscription.TenantId));
        return true;
    }

    /// <summary>
    /// C2 al fin del período: los add-ons y asientos siguen el ciclo nuevo de la base desde su próxima renovación, al otro
    /// precio que la oficina ya tiene guardado de su edición (PRC-02), no al del catálogo de hoy. Uno que no pueda (sin
    /// precio, renovación en curso) se avisa y sigue como estaba.
    /// </summary>
    private static async Task RepriceExtrasForNewCycleAsync(
        JobUnitContext<SubscriptionDbContext> unit,
        TenantSubscription subscription,
        ILogger logger,
        DateTime nowUtc,
        CancellationToken ct
    )
    {
        var cycle = subscription.BillingCycle;
        var addOns = await unit
            .Services.GetRequiredService<ITenantAddOnRepository>()
            .GetByTenantIdForUpdateAsync(subscription.TenantId, ct);
        var definitions = unit.Services.GetRequiredService<IAddOnDefinitionRepository>();
        foreach (var addOn in addOns.Where(a => a.Status is AddOnStatus.Active or AddOnStatus.PastDue))
        {
            var catalog = addOn.ContractedPrice.IsRecorded
                ? null
                : await definitions.GetByIdAsync(addOn.AddOnDefinitionId, ct);
            var price = ExtraCycleRepricing.AddOnPrice(addOn, cycle, catalog);
            var repriced = price is not null
                ? addOn.RepriceForNextRenewal(cycle, price, Guid.Empty, nowUtc)
                : Result.Failure(BillingCycleSwitch.PriceMissing);
            if (repriced.IsFailure)
                logger.LogWarning(
                    "Add-on {TenantAddOnId} keeps its billing cycle after the switch to {Cycle}: {Code}.",
                    addOn.Id,
                    cycle,
                    repriced.Error.Code
                );
        }

        var seats = await unit
            .Services.GetRequiredService<ISubscriptionSeatRepository>()
            .GetByTenantIdForUpdateAsync(subscription.TenantId, ct);
        var pricing = await unit.Services.GetRequiredService<ISeatPricingRepository>().GetAsync(ct);
        foreach (var seat in seats.Where(s => s.Status is SeatStatus.Active or SeatStatus.PastDue))
        {
            var price = ExtraCycleRepricing.SeatPrice(seat, cycle, pricing);
            var repriced = price is not null
                ? seat.RepriceForNextRenewal(cycle, price, Guid.Empty, nowUtc)
                : Result.Failure(BillingCycleSwitch.PriceMissing);
            if (repriced.IsFailure)
                logger.LogWarning(
                    "Seat {SeatId} keeps its billing cycle after the switch to {Cycle}: {Code}.",
                    seat.Id,
                    cycle,
                    repriced.Error.Code
                );
        }
    }
}
