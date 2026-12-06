using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using TaxVision.Scribe.Application.Platform;
using TaxVision.Scribe.Domain;
using TaxVision.Scribe.Domain.Templates;
using TaxVision.Scribe.Domain.ValueObjects;
using Wolverine;

namespace TaxVision.Scribe.Application.Templates.Commands;

public sealed record CreateEmailTemplateCommand(
    TemplateScope Scope,
    Guid? TenantId,
    bool IsPlatformAdmin,
    string TemplateKey,
    string Name,
    string? Description,
    Guid CreatedByUserId,
    TemplateChannel Channel = TemplateChannel.Email,
    PlatformOperatorStamp? Operator = null
);

public static class CreateEmailTemplateHandler
{
    public static async Task<Result<EmailTemplateResponse>> Handle(
        CreateEmailTemplateCommand command,
        IEmailTemplateRepository repository,
        TemplateKeyPolicy keyPolicy,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        if (command.Scope == TemplateScope.System && !command.IsPlatformAdmin)
            return Result.Failure<EmailTemplateResponse>(
                new Error("EmailTemplate.Forbidden", "Only platform administrators can manage system templates.")
            );

        if (command.Scope == TemplateScope.Tenant && (command.TenantId is null || command.TenantId == Guid.Empty))
            return Result.Failure<EmailTemplateResponse>(
                new Error("EmailTemplate.Tenant", "A tenant context is required for tenant templates.")
            );

        var templateKeyResult = TemplateKey.Create(command.TemplateKey);
        if (templateKeyResult.IsFailure)
            return Result.Failure<EmailTemplateResponse>(templateKeyResult.Error);
        var overrideError = await OverrideErrorAsync(command, templateKeyResult.Value, repository, keyPolicy, ct);
        if (overrideError is not null)
            return Result.Failure<EmailTemplateResponse>(overrideError);

        var templateResult = EmailTemplate.CreateNew(
            command.Scope,
            command.Scope == TemplateScope.Tenant ? command.TenantId : null,
            templateKeyResult.Value,
            command.Name,
            command.Description,
            command.CreatedByUserId,
            DateTime.UtcNow,
            command.Channel
        );
        if (templateResult.IsFailure)
            return Result.Failure<EmailTemplateResponse>(templateResult.Error);

        // V2-F2-L09: el registro del operador se arma antes de guardar y sale después.
        var template = templateResult.Value;
        var audit = ScribeOperatorAudit.Build(
            command.Operator,
            ScribeOperatorAudit.TemplateCreated,
            ScribeOperatorAudit.EmailTemplateResource,
            template.Id.ToString(),
            after: Snapshot(template),
            targetTenantId: template.TenantId
        );
        if (audit.IsFailure)
            return Result.Failure<EmailTemplateResponse>(audit.Error);

        await repository.AddAsync(template, ct);
        await unitOfWork.SaveChangesAsync(ct);
        await ScribeOperatorAudit.PublishAsync(bus, audit.Value);
        return Result.Success(EmailTemplateMapper.ToResponse(template));
    }

    // Solo identidad de la plantilla: ni nombre ni descripción.
    internal static object Snapshot(EmailTemplate template) =>
        new
        {
            templateKey = template.TemplateKey.Value,
            scope = template.Scope.ToString(),
            channel = template.Channel.ToString(),
        };

    // Un override de oficina solo vale para una clave sustituible y con el canal de la plantilla del sistema
    // (con otro canal, el render la rechazaría).
    private static async Task<Error?> OverrideErrorAsync(
        CreateEmailTemplateCommand command,
        TemplateKey templateKey,
        IEmailTemplateRepository repository,
        TemplateKeyPolicy keyPolicy,
        CancellationToken ct
    )
    {
        if (command.Scope != TemplateScope.Tenant)
            return null;
        if (TemplateErrors.ProtectedKey(command.Scope, templateKey, keyPolicy) is { } protectedKey)
            return protectedKey;
        var system = await repository.GetByKeyAsync(templateKey, null, ct);
        return system.IsSuccess && system.Value.Channel != command.Channel
            ? new Error(
                "EmailTemplate.ChannelMismatch",
                "A tenant override must use the same channel as the system template it replaces."
            )
            : null;
    }
}
