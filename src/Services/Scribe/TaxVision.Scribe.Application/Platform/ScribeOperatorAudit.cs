using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Platform.OperatorAudit;
using BuildingBlocks.Results;
using Wolverine;

namespace TaxVision.Scribe.Application.Platform;

/// <summary>
/// V2-F2-L09: acciones de operador que Scribe registra en la auditoría de plataforma. Solo con el sello del comando
/// (lo pone la Api para un PlatformAdmin con la auditoría encendida). Se arma antes de guardar y se publica después.
/// Sin contenido: ni HTML, ni asuntos, ni textos libres, ni bytes.
/// </summary>
public static class ScribeOperatorAudit
{
    public const string SourceService = "Scribe";
    public const string EmailTemplateResource = "EmailTemplate";
    public const string SystemAssetResource = "SystemAsset";
    public const string EventMappingResource = "EventTemplateMapping";
    public const string EmailLayoutResource = "EmailLayout";

    public const string TemplateCreated = "scribe.email_template_created";
    public const string TemplateDraftAdded = "scribe.email_template_draft_added";
    public const string TemplateVersionPublished = "scribe.email_template_version_published";
    public const string TemplateVersionRestored = "scribe.email_template_version_restored";
    public const string TemplateDispatchScopeChanged = "scribe.email_template_dispatch_scope_changed";
    public const string SystemHeaderLogoReplaced = "scribe.system_header_logo_replaced";
    public const string EventMappingCreated = "scribe.event_mapping_created";
    public const string EventMappingUpdated = "scribe.event_mapping_updated";
    public const string EventMappingDeleted = "scribe.event_mapping_deleted";

    // V2-F8-L13: layouts de sistema.
    public const string LayoutCreated = "scribe.email_layout_created";
    public const string LayoutDraftAdded = "scribe.email_layout_draft_added";
    public const string LayoutVersionPublished = "scribe.email_layout_version_published";

    public static Result<PlatformOperatorActionRecordedIntegrationEvent?> Build(
        PlatformOperatorStamp? stamp,
        string action,
        string resourceType,
        string resourceId,
        object? before = null,
        object? after = null,
        Guid? targetTenantId = null,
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

    /// <summary>Solo viaja el motivo que cumple <see cref="PlatformReason"/>.</summary>
    public static string? ReasonOf(string? reason) =>
        PlatformReason.Create(reason) is { IsSuccess: true } parsed ? parsed.Value.Value : null;

    public static async Task PublishAsync(IMessageBus bus, PlatformOperatorActionRecordedIntegrationEvent? record)
    {
        if (record is not null)
            await bus.PublishAsync(record);
    }
}
