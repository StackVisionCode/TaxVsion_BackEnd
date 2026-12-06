using System.Text.Json;
using BuildingBlocks.Common;
using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using Microsoft.Extensions.Options;
using TaxVision.Subscription.Application.Abstractions;
using TaxVision.Subscription.Application.Catalog.Audit;
using TaxVision.Subscription.Application.Catalog.Confirmation;
using TaxVision.Subscription.Application.Platform;
using TaxVision.Subscription.Application.Subscriptions.IntegrationEvents;
using TaxVision.Subscription.Domain.Catalog;
using TaxVision.Subscription.Domain.Plans;
using TaxVision.Subscription.Domain.ValueObjects;
using Wolverine;

namespace TaxVision.Subscription.Application.Plans.Commands.PlanSales;

// Cargan, piden al plan, auditan y guardan. El aviso del catálogo sale de los eventos de dominio del plan.

public static class PutPlanOnSaleHandler
{
    public static async Task<Result> Handle(
        PutPlanOnSaleCommand command,
        IPlanRepository plans,
        IUnitOfWork unitOfWork,
        ICatalogAuditLog audit,
        ICorrelationContext correlation,
        IMessageBus bus,
        CancellationToken ct
    ) =>
        await PlanChange.PublishOperatorAuditAsync(
            bus,
            await PlanChange.ApplyAsync(
                command.PlanId,
                command.ActorUserId,
                "plan.put_on_sale",
                command.Operator,
                (plan, now) => plan.PutOnSale(command.ActorUserId, now),
                plans,
                unitOfWork,
                audit,
                correlation,
                ct
            )
        );
}

/// <summary>Operación peligrosa: exige la vista previa (token) y un motivo.</summary>
public static class WithdrawPlanFromSaleHandler
{
    public static async Task<Result> Handle(
        WithdrawPlanFromSaleCommand command,
        IPlanRepository plans,
        IPlanSubscriptionsAcrossTenants subscriptions,
        IUnitOfWork unitOfWork,
        IOptions<SubscriptionOptions> options,
        ICatalogAuditLog audit,
        ICorrelationContext correlation,
        IMessageBus bus,
        CancellationToken ct
    ) =>
        await PlanChange.PublishOperatorAuditAsync(
            bus,
            await PlanChange.ApplyConfirmedAsync(
                new ConfirmedPlanOperation(
                    command.PlanId,
                    command.ActorUserId,
                    PlanOperation.WithdrawFromSale,
                    command.ConfirmationToken,
                    command.Reason,
                    "plan.withdrawn_from_sale",
                    command.Operator
                ),
                (plan, now) => plan.WithdrawFromSale(command.ActorUserId, now),
                plans,
                subscriptions,
                unitOfWork,
                options.Value,
                audit,
                correlation,
                ct
            )
        );
}

public static class SetPlanSalesRankHandler
{
    public static async Task<Result> Handle(
        SetPlanSalesRankCommand command,
        IPlanRepository plans,
        IUnitOfWork unitOfWork,
        ICatalogAuditLog audit,
        ICorrelationContext correlation,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var rank = SalesRank.Create(command.Rank);
        if (rank.IsFailure)
            return Result.Failure(rank.Error);

        return await PlanChange.PublishOperatorAuditAsync(
            bus,
            await PlanChange.ApplyAsync(
                command.PlanId,
                command.ActorUserId,
                "plan.rank",
                command.Operator,
                (plan, now) => plan.SetSalesRank(rank.Value, command.ActorUserId, now),
                plans,
                unitOfWork,
                audit,
                correlation,
                ct
            )
        );
    }
}

public static class SetPlanFeaturedHandler
{
    public static async Task<Result> Handle(
        SetPlanFeaturedCommand command,
        IPlanRepository plans,
        IUnitOfWork unitOfWork,
        ICatalogAuditLog audit,
        ICorrelationContext correlation,
        IMessageBus bus,
        CancellationToken ct
    ) =>
        await PlanChange.PublishOperatorAuditAsync(
            bus,
            await PlanChange.ApplyAsync(
                command.PlanId,
                command.ActorUserId,
                "plan.featured",
                command.Operator,
                (plan, now) => plan.SetFeatured(command.IsFeatured, command.ActorUserId, now),
                plans,
                unitOfWork,
                audit,
                correlation,
                ct
            )
        );
}

/// <summary>Datos de una operación peligrosa confirmada.</summary>
public sealed record ConfirmedPlanOperation(
    Guid PlanId,
    Guid ActorUserId,
    PlanOperation Operation,
    string? ConfirmationToken,
    string? Reason,
    string AuditAction,
    PlatformOperatorStamp? Operator = null
);

/// <summary>El plan cambiado y el registro del operador (null sin sello o sin cambio), para publicar tras guardar.</summary>
public sealed record PlanChangeOutcome(
    SubscriptionPlan Plan,
    PlatformOperatorActionRecordedIntegrationEvent? OperatorAudit
);

/// <summary>
/// Pasos comunes de un cambio de plan del admin: cargar, foto de antes, cambiar, foto de después, auditar si cambió
/// algo y guardar en la misma transacción. Devuelve el plan y el registro del operador para publicar después de guardar.
/// </summary>
public static class PlanChange
{
    private static readonly Error PlanNotFound = new("Plan.NotFound", "Plan not found.");

    public static async Task<Result<PlanChangeOutcome>> ApplyAsync(
        Guid planId,
        Guid actorUserId,
        string action,
        PlatformOperatorStamp? operatorStamp,
        Func<SubscriptionPlan, DateTime, Result> change,
        IPlanRepository plans,
        IUnitOfWork unitOfWork,
        ICatalogAuditLog audit,
        ICorrelationContext correlation,
        CancellationToken ct
    )
    {
        var plan = await plans.GetByIdForUpdateAsync(planId, ct);
        if (plan is null)
            return Result.Failure<PlanChangeOutcome>(PlanNotFound);

        return await ChangeAndAuditAsync(
            plan,
            actorUserId,
            action,
            null,
            operatorStamp,
            change,
            unitOfWork,
            audit,
            correlation,
            ct
        );
    }

    public static async Task<Result<PlanChangeOutcome>> ApplyConfirmedAsync(
        ConfirmedPlanOperation operation,
        Func<SubscriptionPlan, DateTime, Result> change,
        IPlanRepository plans,
        IPlanSubscriptionsAcrossTenants subscriptions,
        IUnitOfWork unitOfWork,
        SubscriptionOptions options,
        ICatalogAuditLog audit,
        ICorrelationContext correlation,
        CancellationToken ct
    )
    {
        var request = PlanOperationConfirmation.ValidateRequest(operation.ConfirmationToken, operation.Reason);
        if (request.IsFailure)
            return Result.Failure<PlanChangeOutcome>(request.Error);

        var plan = await plans.GetByIdForUpdateAsync(operation.PlanId, ct);
        if (plan is null)
            return Result.Failure<PlanChangeOutcome>(PlanNotFound);

        var confirmed = await PlanOperationConfirmation.ConfirmAsync(
            plan,
            operation.Operation,
            operation.ConfirmationToken!,
            plans,
            subscriptions,
            options,
            ct
        );
        if (confirmed.IsFailure)
            return Result.Failure<PlanChangeOutcome>(confirmed.Error);

        return await ChangeAndAuditAsync(
            plan,
            operation.ActorUserId,
            operation.AuditAction,
            operation.Reason!.Trim(),
            operation.Operator,
            change,
            unitOfWork,
            audit,
            correlation,
            ct
        );
    }

    /// <summary>Publica el registro del operador (después de guardar) y devuelve el resultado del cambio.</summary>
    public static async Task<Result> PublishOperatorAuditAsync(IMessageBus bus, Result<PlanChangeOutcome> changed)
    {
        if (changed.IsFailure)
            return changed;

        await SubscriptionOperatorAudit.PublishAsync(bus, changed.Value.OperatorAudit);
        return Result.Success();
    }

    /// <summary>Misma regla que la auditoría del catálogo: solo cuenta un cambio en la foto.</summary>
    public static bool Changed(object before, object after) =>
        JsonSerializer.Serialize(before) != JsonSerializer.Serialize(after);

    private static async Task<Result<PlanChangeOutcome>> ChangeAndAuditAsync(
        SubscriptionPlan plan,
        Guid actorUserId,
        string action,
        string? reason,
        PlatformOperatorStamp? operatorStamp,
        Func<SubscriptionPlan, DateTime, Result> change,
        IUnitOfWork unitOfWork,
        ICatalogAuditLog audit,
        ICorrelationContext correlation,
        CancellationToken ct
    )
    {
        var nowUtc = DateTime.UtcNow;
        var before = CatalogAuditViews.Of(plan);
        var result = change(plan, nowUtc);
        if (result.IsFailure)
            return Result.Failure<PlanChangeOutcome>(result.Error);

        var after = CatalogAuditViews.Of(plan);
        // Un pedido repetido no deja registro del operador, como en el catálogo.
        var operatorAudit = SubscriptionOperatorAudit.ForCatalog(
            Changed(before, after) ? operatorStamp : null,
            action,
            CatalogAuditViews.Target(plan),
            reason
        );
        if (operatorAudit.IsFailure)
            return Result.Failure<PlanChangeOutcome>(operatorAudit.Error);

        await CatalogAudit.RecordIfChangedAsync(
            audit,
            CatalogAuditActor.ForUser(actorUserId),
            action,
            CatalogAuditViews.Target(plan),
            before,
            after,
            reason,
            correlation.CorrelationId,
            nowUtc,
            ct
        );
        await unitOfWork.SaveChangesAsync(ct);
        return Result.Success(new PlanChangeOutcome(plan, operatorAudit.Value));
    }
}
