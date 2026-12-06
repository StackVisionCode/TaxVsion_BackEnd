using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Platform.OperatorAudit;
using BuildingBlocks.Results;
using Microsoft.Extensions.Logging;
using Wolverine;

namespace TaxVision.Signature.Application.Platform;

/// <summary>
/// V2-F2-L07: acciones de operador que Signature registra en la auditoría de plataforma. Solo con el sello del
/// comando (lo pone la Api para un PlatformAdmin con la auditoría encendida). Se publica después de guardar.
/// </summary>
public static class SignatureOperatorAudit
{
    public const string SourceService = "Signature";
    public const string SettingsResource = "TenantSignatureSettings";
    public const string PlatformSettingsResource = "SignaturePlatformSettings";
    public const string QuotaPolicyResource = "SignatureQuotaPolicy";
    public const string RequestResource = "SignatureRequest";
    public const string RepairResource = "SignatureRepair";

    /// <summary>Recurso de una reparación sin oficina: todas.</summary>
    public const string AllTenants = "all-tenants";

    public const string PlanConstraintsApplied = "signature.plan_constraints_applied";
    public const string PlatformSettingsUpdated = "signature.platform_settings_updated";
    public const string QuotaPolicyChanged = "signature.quota_policy_changed";
    public const string SealedOwnersReassigned = "signature.repair.sealed_owners_reassigned";
    public const string FileSourcesRedeclared = "signature.repair.file_sources_redeclared";
    public const string PortalCopiesBackfilled = "signature.repair.portal_copies_backfilled";
    public const string CompletionReconciled = "signature.repair.completion_reconciled";
    public const string RequestResealed = "signature.repair.request_resealed";
    public const string SealingRetried = "signature.sealing_retried";
    public const string SealedAuditLinesBackfilled = "signature.repair.sealed_audit_lines_backfilled";
    public const string CompletedAuditLinesBackfilled = "signature.repair.completed_audit_lines_backfilled";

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
