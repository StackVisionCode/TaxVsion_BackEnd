using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using TaxVision.Scribe.Application.Platform;
using TaxVision.Scribe.Domain.Templates;
using Wolverine;

namespace TaxVision.Scribe.Application.Templates.Commands;

/// <summary><c>POST /scribe/templates/{id}/versions/{versionId}/restore</c>.</summary>
public sealed record RestoreEmailTemplateVersionCommand(
    Guid TemplateId,
    Guid VersionId,
    Guid? TenantId,
    bool IsPlatformAdmin,
    PlatformOperatorStamp? Operator = null
);

/// <summary>
/// SCR-PD: restaura una versión archivada como borrador nuevo. Mismas reglas de dueño que escribir; una oficina solo
/// sobre una clave sustituible (hoy ninguna, SCR-007); lo que siembra el código no se restaura por la API.
/// </summary>
public static class RestoreEmailTemplateVersionHandler
{
    public static async Task<Result<EmailTemplateVersionResponse>> Handle(
        RestoreEmailTemplateVersionCommand command,
        IEmailTemplateRepository templates,
        TemplateKeyPolicy keyPolicy,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        TimeProvider clock,
        CancellationToken ct
    )
    {
        var templateResult = await templates.GetByIdAsync(command.TemplateId, ct);
        if (templateResult.IsFailure)
            return Result.Failure<EmailTemplateVersionResponse>(templateResult.Error);

        var template = templateResult.Value;
        var denied =
            AddEmailTemplateDraftVersionHandler.AuthorizeWrite(
                template.Scope,
                template.TenantId,
                command.TenantId,
                command.IsPlatformAdmin
            )
            ?? TemplateErrors.ProtectedKey(template.Scope, template.TemplateKey, keyPolicy)
            ?? TemplateErrors.ManagedByCode(template.Scope, template.TemplateKey, keyPolicy);
        if (denied is not null)
            return Result.Failure<EmailTemplateVersionResponse>(denied);

        // V2-F2-L09: antes de crear el borrador; el "after" es lo pedido (desde qué versión).
        var audit = ScribeOperatorAudit.Build(
            command.Operator,
            ScribeOperatorAudit.TemplateVersionRestored,
            ScribeOperatorAudit.EmailTemplateResource,
            template.Id.ToString(),
            new { templateKey = template.TemplateKey.Value, versionCount = template.Versions.Count },
            new { templateKey = template.TemplateKey.Value, restoredFromVersionId = command.VersionId },
            template.TenantId
        );
        if (audit.IsFailure)
            return Result.Failure<EmailTemplateVersionResponse>(audit.Error);

        var restored = template.StartDraftFrom(command.VersionId, clock.GetUtcNow().UtcDateTime);
        if (restored.IsFailure)
            return Result.Failure<EmailTemplateVersionResponse>(restored.Error);

        await unitOfWork.SaveChangesAsync(ct);
        await ScribeOperatorAudit.PublishAsync(bus, audit.Value);
        return Result.Success(EmailTemplateMapper.ToVersionResponse(restored.Value));
    }
}
