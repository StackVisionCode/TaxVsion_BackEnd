using BuildingBlocks.Authorization;
using BuildingBlocks.Common;
using BuildingBlocks.Messaging.SubscriptionIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using BuildingBlocks.Tenancy;
using TaxVision.Subscription.Application.Abstractions;
using TaxVision.Subscription.Application.Catalog.Abstractions;
using TaxVision.Subscription.Application.Catalog.Audit;
using TaxVision.Subscription.Application.Platform;
using TaxVision.Subscription.Domain.Catalog;
using Wolverine;

namespace TaxVision.Subscription.Application.Catalog.Commands.CreateModule;

public static class CreateModuleHandler
{
    public static async Task<Result<Guid>> Handle(
        CreateModuleCommand command,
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
        // P-09: un módulo que el mapa de permisos no conoce no gatearía nada aunque el plan lo cobre.
        if (!PermissionModuleMap.KnownModules.Contains(normalizedCode))
            return Result.Failure<Guid>(UnknownToPermissionGate(normalizedCode));

        await using var lease = await serializer.AcquireAsync(normalizedCode, ct);

        if (await modules.GetByCodeAsync(normalizedCode, ct) is not null)
            return Result.Failure<Guid>(
                new Error("Module.CodeAlreadyExists", $"Module '{normalizedCode}' already exists.")
            );

        var created = Module.Create(normalizedCode, command.Name, command.Description);
        if (created.IsFailure)
            return Result.Failure<Guid>(created.Error);

        var module = created.Value;
        var applied = ModuleCatalogRules.Apply(
            module,
            command.Category,
            command.AddonPriceMonthlyUsd,
            command.AddonPriceYearlyUsd
        );
        if (applied.IsFailure)
            return Result.Failure<Guid>(applied.Error);

        var operatorAudit = SubscriptionOperatorAudit.ForCatalog(
            command.Operator,
            "module.created",
            CatalogAuditViews.Target(module)
        );
        if (operatorAudit.IsFailure)
            return Result.Failure<Guid>(operatorAudit.Error);

        await modules.AddAsync(module, ct);
        await CatalogAudit.RecordAsync(
            audit,
            CatalogAuditActor.ForUser(command.ActorUserId),
            "module.created",
            CatalogAuditViews.Target(module),
            before: null,
            CatalogAuditViews.Of(module),
            reason: null,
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
                OldCategory = "None",
                NewCategory = module.Category.ToString(),
                IsSellableAsAddon = module.IsSellableAsAddon,
                CorrelationId = correlation.CorrelationId,
            }
        );
        await bus.PublishAsync(
            new CatalogChangedIntegrationEvent
            {
                TenantId = PlatformTenant.Id,
                ChangeKind = "module.created",
                EntityId = module.Id,
                EntityCode = module.Code,
                CorrelationId = correlation.CorrelationId,
            }
        );
        await SubscriptionOperatorAudit.PublishAsync(bus, operatorAudit.Value);

        return Result.Success(module.Id);
    }

    private static Error UnknownToPermissionGate(string code) =>
        new Error(
            "Module.UnknownToPermissionGate",
            $"Module '{code}' has no permissions mapped to it, so the plan could not enforce it."
        ).WithParams(("code", code));
}
