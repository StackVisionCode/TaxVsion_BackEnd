using BuildingBlocks.Common;
using BuildingBlocks.Messaging.SubscriptionIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using BuildingBlocks.Tenancy;
using TaxVision.Subscription.Application.Abstractions;
using TaxVision.Subscription.Application.Catalog.Abstractions;
using TaxVision.Subscription.Application.Catalog.Audit;
using TaxVision.Subscription.Application.Catalog.PriceChanges;
using TaxVision.Subscription.Application.Entitlements.Commands.RecalculateEntitlementsForAllPlans;
using TaxVision.Subscription.Application.Platform;
using TaxVision.Subscription.Domain.Catalog;
using Wolverine;

namespace TaxVision.Subscription.Application.Catalog.Commands.UpdateModule;

public static class UpdateModuleHandler
{
    public static async Task<Result> Handle(
        UpdateModuleCommand command,
        IModuleRepository modules,
        IModuleEditSerializer serializer,
        IUnitOfWork unitOfWork,
        ICatalogAuditLog audit,
        IMessageBus bus,
        ICorrelationContext correlation,
        CancellationToken ct
    )
    {
        var normalizedCode = command.Code.Trim().ToLowerInvariant();
        await using var lease = await serializer.AcquireAsync(normalizedCode, ct);

        var module = await modules.GetByCodeForUpdateAsync(normalizedCode, ct);
        if (module is null)
            return Result.Failure(new Error("Module.NotFound", "Module does not exist."));

        var before = CatalogAuditViews.Of(module);
        var oldCategory = module.Category;
        var oldSellable = module.IsSellableAsAddon;
        var oldMonthlyPrice = module.AddonPriceMonthlyUsd;
        var oldYearlyPrice = module.AddonPriceYearlyUsd;

        // El precio de un add-on que ya se vende cambia con motivo, como el de cualquier add-on (antes de tocar nada).
        if (RepricesSoldAddOn(command, oldSellable, oldMonthlyPrice, oldYearlyPrice))
        {
            var reason = PriceChangeReason.Validate(command.Reason);
            if (reason.IsFailure)
                return reason;
        }

        var applied = ModuleCatalogRules.Apply(
            module,
            command.Category,
            command.AddonPriceMonthlyUsd,
            command.AddonPriceYearlyUsd
        );
        if (applied.IsFailure)
            return applied;

        var structureChanged = oldCategory != module.Category || oldSellable != module.IsSellableAsAddon;
        var priceChanged =
            oldMonthlyPrice != module.AddonPriceMonthlyUsd || oldYearlyPrice != module.AddonPriceYearlyUsd;
        if (!structureChanged && !priceChanged)
            return Result.Success();

        var operatorAudit = SubscriptionOperatorAudit.ForCatalog(
            command.Operator,
            "module.updated",
            CatalogAuditViews.Target(module),
            command.Reason
        );
        if (operatorAudit.IsFailure)
            return operatorAudit;

        await CatalogAudit.RecordIfChangedAsync(
            audit,
            CatalogAuditActor.ForUser(command.ActorUserId),
            "module.updated",
            CatalogAuditViews.Target(module),
            before,
            CatalogAuditViews.Of(module),
            command.Reason,
            correlation.CorrelationId,
            DateTime.UtcNow,
            ct
        );
        await unitOfWork.SaveChangesAsync(ct);
        await bus.PublishAsync(
            new ModuleCategoryChangedIntegrationEvent
            {
                TenantId = PlatformTenant.Id,
                ModuleCode = module.Code,
                OldCategory = oldCategory.ToString(),
                NewCategory = module.Category.ToString(),
                IsSellableAsAddon = module.IsSellableAsAddon,
                CorrelationId = correlation.CorrelationId,
            }
        );
        await bus.PublishAsync(
            new CatalogChangedIntegrationEvent
            {
                TenantId = PlatformTenant.Id,
                ChangeKind = "module.configuration",
                EntityId = module.Id,
                EntityCode = module.Code,
                CorrelationId = correlation.CorrelationId,
            }
        );

        if (structureChanged)
            await bus.PublishAsync(new RecalculateEntitlementsForAllPlansCommand());
        await SubscriptionOperatorAudit.PublishAsync(bus, operatorAudit.Value);

        return Result.Success();
    }

    private static bool RepricesSoldAddOn(
        UpdateModuleCommand command,
        bool wasSellable,
        decimal? oldMonthly,
        decimal? oldYearly
    ) =>
        wasSellable
        && command.AddonPriceMonthlyUsd is { } monthly
        && command.AddonPriceYearlyUsd is { } yearly
        && (monthly != oldMonthly || yearly != oldYearly);
}
