using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using TaxVision.Scribe.Application.Platform;
using TaxVision.Scribe.Domain;
using TaxVision.Scribe.Domain.EventMappings;
using TaxVision.Scribe.Domain.ValueObjects;
using Wolverine;

namespace TaxVision.Scribe.Application.EventMappings.Commands;

public sealed record CreateEventTemplateMappingCommand(
    TemplateScope Scope,
    Guid? TenantId,
    bool IsPlatformAdmin,
    string EventKey,
    string TemplateKey,
    string? Locale,
    int Priority,
    PlatformOperatorStamp? Operator = null
);

public static class CreateEventTemplateMappingHandler
{
    public static async Task<Result<EventTemplateMappingResponse>> Handle(
        CreateEventTemplateMappingCommand command,
        IEventTemplateMappingRepository repository,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        if (command.Scope == TemplateScope.System && !command.IsPlatformAdmin)
            return Result.Failure<EventTemplateMappingResponse>(
                new Error("EventTemplateMapping.Forbidden", "Only platform administrators can manage system mappings.")
            );

        // SCR-002: los mappings de oficina no participan en el render; no se crean más.
        if (command.Scope == TemplateScope.Tenant)
            return Result.Failure<EventTemplateMappingResponse>(EventMappingErrors.TenantMappingsNotAllowed);

        var eventKeyResult = EventKey.Create(command.EventKey);
        if (eventKeyResult.IsFailure)
            return Result.Failure<EventTemplateMappingResponse>(eventKeyResult.Error);

        var templateKeyResult = TemplateKey.Create(command.TemplateKey);
        if (templateKeyResult.IsFailure)
            return Result.Failure<EventTemplateMappingResponse>(templateKeyResult.Error);

        Locale? locale = null;
        if (!string.IsNullOrWhiteSpace(command.Locale))
        {
            var localeResult = Locale.Create(command.Locale);
            if (localeResult.IsFailure)
                return Result.Failure<EventTemplateMappingResponse>(localeResult.Error);
            locale = localeResult.Value;
        }

        var mappingResult = EventTemplateMapping.CreateNew(
            command.Scope,
            command.Scope == TemplateScope.Tenant ? command.TenantId : null,
            eventKeyResult.Value,
            templateKeyResult.Value,
            locale,
            command.Priority,
            DateTime.UtcNow
        );
        if (mappingResult.IsFailure)
            return Result.Failure<EventTemplateMappingResponse>(mappingResult.Error);

        // V2-F2-L09: el registro se arma antes de guardar y sale después.
        var mapping = mappingResult.Value;
        var audit = ScribeOperatorAudit.Build(
            command.Operator,
            ScribeOperatorAudit.EventMappingCreated,
            ScribeOperatorAudit.EventMappingResource,
            mapping.Id.ToString(),
            after: Snapshot(mapping),
            targetTenantId: mapping.TenantId
        );
        if (audit.IsFailure)
            return Result.Failure<EventTemplateMappingResponse>(audit.Error);

        await repository.AddAsync(mapping, ct);
        await unitOfWork.SaveChangesAsync(ct);
        await ScribeOperatorAudit.PublishAsync(bus, audit.Value);
        return Result.Success(EventTemplateMappingMapper.ToResponse(mapping));
    }

    // Identidad y destino de la regla: claves, idioma, prioridad y si está encendida.
    internal static object Snapshot(EventTemplateMapping mapping) =>
        new
        {
            eventKey = mapping.EventKey.Value,
            templateKey = mapping.TemplateKey.Value,
            scope = mapping.Scope.ToString(),
            locale = mapping.Locale?.Value,
            priority = mapping.Priority,
            enabled = mapping.Enabled,
        };
}
