using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Platform.OperatorAudit;
using BuildingBlocks.Results;
using TaxVision.Subscription.Domain.Catalog;
using Wolverine;

namespace TaxVision.Subscription.Application.Platform;

/// <summary>
/// V2-F2-L05: acciones de operador que Subscription registra en la auditoría de plataforma. Solo con el sello del
/// comando (lo pone la Api para un PlatformAdmin con la auditoría encendida). Es un resumen: el antes/después
/// completo del catálogo sigue en CatalogAuditEntries. Se arma antes de guardar y se publica después.
/// </summary>
public static class SubscriptionOperatorAudit
{
    public const string SourceService = "Subscription";
    public const string SubscriptionResource = "Subscription";

    public const string SubscriptionSuspended = "subscription.suspended";
    public const string SubscriptionReactivated = "subscription.reactivated";
    public const string SubscriptionRenewed = "subscription.renewed";
    public const string SeatRenewed = "subscription.seat_renewed";
    public const string AddOnRenewed = "subscription.addon_renewed";
    public const string EntitlementsRecalculated = "subscription.entitlements_recalculated";
    public const string PlanEntitlementsRecalculated = "subscription.plan_entitlements_recalculated";
    public const string AllEntitlementsRecalculated = "subscription.all_entitlements_recalculated";
    public const string EntitlementOverrideSet = "subscription.entitlement_override_set";
    public const string EntitlementOverrideRemoved = "subscription.entitlement_override_removed";
    public const string DiscountGranted = "subscription.discount_granted";
    public const string DiscountEnded = "subscription.discount_ended";
    public const string OverridesViewed = "subscription.overrides_viewed";
    public const string EffectiveConfigurationViewed = "subscription.effective_configuration_viewed";
    public const string PlanChangedByOperator = "subscription.plan_changed_by_operator";

    /// <summary>PW-05: el operador propone; la oficina aprueba o rechaza.</summary>
    public const string PlanChangeProposedByOperator = "subscription.plan_change_proposed_by_operator";
    public const string PeriodExtended = "subscription.period_extended";
    public const string CommercialSettingsChanged = "subscription.commercial_settings_changed";

    /// <summary>Acción de catálogo: el mismo nombre que su entrada en CatalogAuditEntries, con prefijo.</summary>
    public static string CatalogAction(string catalogAction) => "catalog." + catalogAction;

    public static Result<PlatformOperatorActionRecordedIntegrationEvent?> Build(
        PlatformOperatorStamp? stamp,
        string action,
        string resourceType,
        string resourceId,
        Guid? targetTenantId = null,
        object? after = null,
        string? reason = null,
        bool sensitiveRead = false
    ) =>
        PlatformOperatorAudit.BuildFor(
            stamp,
            SourceService,
            new PlatformOperatorAction(action, resourceType, resourceId)
            {
                TargetTenantId = targetTenantId,
                After = after,
                Reason = ReasonOf(reason),
                IsSensitiveRead = sensitiveRead,
            }
        );

    /// <summary>Cambio de catálogo global: el recurso es el mismo objetivo de su entrada de catálogo.</summary>
    public static Result<PlatformOperatorActionRecordedIntegrationEvent?> ForCatalog(
        PlatformOperatorStamp? stamp,
        string catalogAction,
        CatalogAuditTarget target,
        string? reason = null,
        object? after = null
    ) =>
        Build(
            stamp,
            CatalogAction(catalogAction),
            target.EntityType,
            target.EntityId?.ToString() ?? target.EntityCode ?? target.EntityType,
            after: after ?? new { code = target.EntityCode },
            reason: reason
        );

    /// <summary>
    /// El dominio acepta motivos más cortos que <see cref="PlatformReason"/>: solo viaja el que cumple, para no
    /// rechazar un cambio válido. El motivo completo queda en la auditoría propia de la acción.
    /// </summary>
    public static string? ReasonOf(string? reason) =>
        PlatformReason.Create(reason) is { IsSuccess: true } parsed ? parsed.Value.Value : null;

    public static async Task PublishAsync(IMessageBus bus, PlatformOperatorActionRecordedIntegrationEvent? record)
    {
        if (record is not null)
            await bus.PublishAsync(record);
    }
}
