using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Results;
using Wolverine;

namespace TaxVision.Tasks.ClientForms.Application.Common;

/// <summary>
/// V2-F2-L12: escrituras de plataforma de Client Forms (biblioteca y disponibilidad por oficina) en la auditoría
/// del operador. Solo con el sello del comando. Se arma antes de cambiar y se publica después de guardar; sin
/// notas ni textos libres (estos comandos no traen motivo).
/// </summary>
public static class ClientFormsOperatorAudit
{
    // Mismo servicio que TasksOperatorAudit: Client Forms corre dentro de Tasks.
    public const string SourceService = "Tasks";
    public const string LibraryTemplateResource = "FormLibraryTemplate";
    public const string ModuleSettingsResource = "FormModuleSettings";
    public const string IntakeLinkDefaultsResource = "IntakeLinkDefaults";

    public const string LibraryReviewed = "tasks.forms.library_reviewed";
    public const string LibraryListed = "tasks.forms.library_listed";
    public const string LibraryUnlisted = "tasks.forms.library_unlisted";
    public const string ModuleAvailabilityChanged = "tasks.forms.module_availability_changed";
    public const string IntakeLinkDefaultsChanged = "tasks.forms.intake_link_defaults_changed";

    public static Result<PlatformOperatorActionRecordedIntegrationEvent?> Build(
        PlatformOperatorStamp? stamp,
        string action,
        string resourceType,
        string resourceId,
        Guid? targetTenantId = null,
        object? before = null,
        object? after = null
    ) =>
        PlatformOperatorAudit.BuildFor(
            stamp,
            SourceService,
            new PlatformOperatorAction(action, resourceType, resourceId)
            {
                TargetTenantId = targetTenantId,
                Before = before,
                After = after,
            }
        );

    public static async Task PublishAsync(IMessageBus bus, PlatformOperatorActionRecordedIntegrationEvent? record)
    {
        if (record is not null)
            await bus.PublishAsync(record);
    }
}
