using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using TaxVision.Scribe.Application.Platform;
using TaxVision.Scribe.Application.Templates.Storage;
using TaxVision.Scribe.Application.Templates.Validation;
using TaxVision.Scribe.Domain;
using TaxVision.Scribe.Domain.Templates;
using Wolverine;

namespace TaxVision.Scribe.Application.Templates.Commands;

public sealed record PublishEmailTemplateVersionCommand(
    Guid TemplateId,
    Guid VersionId,
    Guid? TenantId,
    bool IsPlatformAdmin,
    Guid PublishedByUserId,
    PlatformOperatorStamp? Operator = null
);

/// <summary>Plan §36 Fase 5, ítem 4 — corre Validate automáticamente y rechaza el publish si hay errores.</summary>
public static class PublishEmailTemplateVersionHandler
{
    public static async Task<Result<EmailTemplateVersionResponse>> Handle(
        PublishEmailTemplateVersionCommand command,
        IEmailTemplateRepository templateRepository,
        ITemplateStorageService storageService,
        EmailHtmlSafetyValidator htmlSafetyValidator,
        TemplateKeyPolicy keyPolicy,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var templateResult = await templateRepository.GetByIdAsync(command.TemplateId, ct);
        if (templateResult.IsFailure)
            return Result.Failure<EmailTemplateVersionResponse>(templateResult.Error);

        var template = templateResult.Value;
        var authError =
            AddEmailTemplateDraftVersionHandler.AuthorizeWrite(
                template.Scope,
                template.TenantId,
                command.TenantId,
                command.IsPlatformAdmin
            )
            ?? TemplateErrors.ProtectedKey(template.Scope, template.TemplateKey, keyPolicy)
            ?? TemplateErrors.ManagedByCode(template.Scope, template.TemplateKey, keyPolicy);
        if (authError is not null)
            return Result.Failure<EmailTemplateVersionResponse>(authError);

        var version = template.Versions.FirstOrDefault(v => v.Id == command.VersionId);
        if (version is null)
            return Result.Failure<EmailTemplateVersionResponse>(
                new Error(
                    "EmailTemplate.VersionNotFound",
                    $"Version {command.VersionId} was not found on this template."
                )
            );

        var validationResult = await TemplateVersionValidator.ValidateAsync(
            version,
            template.Channel,
            template.TenantId,
            storageService,
            htmlSafetyValidator,
            ct,
            TemplateVersionValidator.SystemVariablesFor(template, keyPolicy)
        );
        if (validationResult.IsFailure)
            return Result.Failure<EmailTemplateVersionResponse>(validationResult.Error);

        if (!validationResult.Value.IsValid)
            return Result.Failure<EmailTemplateVersionResponse>(
                new Error(
                    "EmailTemplateVersion.ValidationFailed",
                    string.Join("; ", validationResult.Value.Errors.Select(e => e.Message))
                )
            );

        // V2-F2-L09: el registro se arma antes de publicar (Wolverine guarda aunque el handler falle).
        var current = template.Versions.FirstOrDefault(v => v.Status == EmailVersionStatus.Published);
        var audit = ScribeOperatorAudit.Build(
            command.Operator,
            ScribeOperatorAudit.TemplateVersionPublished,
            ScribeOperatorAudit.EmailTemplateResource,
            template.Id.ToString(),
            new
            {
                templateKey = template.TemplateKey.Value,
                publishedVersionId = current?.Id,
                publishedVersionNumber = current?.VersionNumber,
            },
            new
            {
                templateKey = template.TemplateKey.Value,
                publishedVersionId = version.Id,
                publishedVersionNumber = version.VersionNumber,
            },
            template.TenantId
        );
        if (audit.IsFailure)
            return Result.Failure<EmailTemplateVersionResponse>(audit.Error);

        var publishResult = template.PublishVersion(command.VersionId, command.PublishedByUserId, DateTime.UtcNow);
        if (publishResult.IsFailure)
            return Result.Failure<EmailTemplateVersionResponse>(publishResult.Error);

        await unitOfWork.SaveChangesAsync(ct);
        await ScribeOperatorAudit.PublishAsync(bus, audit.Value);
        return Result.Success(EmailTemplateMapper.ToVersionResponse(version));
    }
}
