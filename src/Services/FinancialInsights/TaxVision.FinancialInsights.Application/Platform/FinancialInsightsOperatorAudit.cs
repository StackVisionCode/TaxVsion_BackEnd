using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Platform.OperatorAudit;
using BuildingBlocks.Results;
using Microsoft.Extensions.Logging;
using Wolverine;

namespace TaxVision.FinancialInsights.Application.Platform;

/// <summary>
/// V2-F2-L10: reparaciones de operador que FinancialInsights registra en la auditoría de plataforma. Solo con el sello del
/// comando (lo pone la Api para un PlatformAdmin con la auditoría encendida). Solo conteos, nunca ids ni textos.
/// </summary>
public static class FinancialInsightsOperatorAudit
{
    public const string SourceService = "FinancialInsights";
    public const string RepairResource = "FinancialInsightsRepair";

    /// <summary>Recurso de una reparación sin oficina: todas.</summary>
    public const string AllTenants = "all-tenants";

    public const string FileSourcesRedeclared = "financialinsights.repair.file_sources_redeclared";

    // Precio de un modelo de IA (sin oficina).
    public const string AiModelPriceChanged = "financialinsights.ai_model_price_changed";
    public const string AiModelPriceResource = "AiModelPrice";

    // Tope de categorías propias por oficina (sin oficina).
    public const string OfficeCategoryLimitChanged = "financialinsights.office_category_limit_changed";
    public const string OfficeCategoryPolicyResource = "OfficeCategoryPolicy";

    public static Result<PlatformOperatorActionRecordedIntegrationEvent?> Build(
        PlatformOperatorStamp? stamp,
        string action,
        string resourceType,
        string resourceId,
        Guid? targetTenantId = null,
        object? before = null,
        object? after = null,
        string? reason = null
    ) =>
        PlatformOperatorAudit.BuildFor(
            stamp,
            SourceService,
            new PlatformOperatorAction(action, resourceType, resourceId)
            {
                TargetTenantId = targetTenantId,
                Before = before,
                After = after,
                Reason = ReasonOf(reason),
            }
        );

    /// <summary>
    /// Reparación ya hecha (o simulada): registra motivo, oficina, <c>dryRun</c> y conteos. Si el registro no se
    /// puede armar solo se anota en el log: la reparación no se deshace por eso.
    /// </summary>
    public static async Task RecordRepairAsync(
        IMessageBus bus,
        PlatformOperatorStamp? stamp,
        string action,
        string resourceType,
        string resourceId,
        Guid? targetTenantId,
        string reason,
        object after,
        ILogger logger
    )
    {
        var built = Build(stamp, action, resourceType, resourceId, targetTenantId, after: after, reason: reason);
        if (built.IsFailure)
        {
            logger.LogWarning("Operator audit for {Action} was not built: {Error}.", action, built.Error.Code);
            return;
        }
        await PublishAsync(bus, built.Value);
    }

    /// <summary>Solo viaja el motivo que cumple <see cref="PlatformReason"/>; el completo queda en el log.</summary>
    public static string? ReasonOf(string? reason) =>
        PlatformReason.Create(reason) is { IsSuccess: true } parsed ? parsed.Value.Value : null;

    public static async Task PublishAsync(IMessageBus bus, PlatformOperatorActionRecordedIntegrationEvent? record)
    {
        if (record is not null)
            await bus.PublishAsync(record);
    }
}
