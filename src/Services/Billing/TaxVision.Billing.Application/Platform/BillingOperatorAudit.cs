using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Platform.OperatorAudit;
using BuildingBlocks.Results;
using Microsoft.Extensions.Logging;
using Wolverine;

namespace TaxVision.Billing.Application.Platform;

/// <summary>
/// V2-F2-L10: reparaciones de operador que Billing registra en la auditoría de plataforma. Solo con el sello del
/// comando (lo pone la Api para un PlatformAdmin con la auditoría encendida). Solo conteos, nunca ids sueltos.
/// </summary>
public static class BillingOperatorAudit
{
    public const string SourceService = "Billing";
    public const string RepairResource = "BillingRepair";

    /// <summary>Recurso de una reparación sin oficina: todas.</summary>
    public const string AllTenants = "all-tenants";

    public const string FileSourcesRedeclared = "billing.repair.file_sources_redeclared";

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
