using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using TaxVision.Scribe.Application.Platform;
using TaxVision.Scribe.Domain;
using TaxVision.Scribe.Domain.ValueObjects;
using Wolverine;

namespace TaxVision.Scribe.Application.EventMappings.Commands;

public sealed record UpdateEventTemplateMappingCommand(
    Guid Id,
    Guid? TenantId,
    bool IsPlatformAdmin,
    string TemplateKey,
    int Priority,
    bool Enabled,
    PlatformOperatorStamp? Operator = null
);

public static class UpdateEventTemplateMappingHandler
{
    public static async Task<Result<EventTemplateMappingResponse>> Handle(
        UpdateEventTemplateMappingCommand command,
        IEventTemplateMappingRepository repository,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var existingResult = await repository.GetByIdAsync(command.Id, ct);
        if (existingResult.IsFailure)
            return Result.Failure<EventTemplateMappingResponse>(existingResult.Error);

        var mapping = existingResult.Value;

        if (mapping.Scope == TemplateScope.System && !command.IsPlatformAdmin)
            return Result.Failure<EventTemplateMappingResponse>(
                new Error("EventTemplateMapping.Forbidden", "Only platform administrators can manage system mappings.")
            );

        if (mapping.Scope == TemplateScope.Tenant && mapping.TenantId != command.TenantId && !command.IsPlatformAdmin)
            return Result.Failure<EventTemplateMappingResponse>(
                new Error("EventTemplateMapping.Forbidden", "This mapping does not belong to your tenant.")
            );

        if (mapping.Scope == TemplateScope.Tenant && !command.IsPlatformAdmin)
            return Result.Failure<EventTemplateMappingResponse>(EventMappingErrors.TenantMappingsNotAllowed);

        var templateKeyResult = TemplateKey.Create(command.TemplateKey);
        if (templateKeyResult.IsFailure)
            return Result.Failure<EventTemplateMappingResponse>(templateKeyResult.Error);

        // V2-F2-L09: antes de tocar la regla; el "after" es lo pedido.
        var audit = ScribeOperatorAudit.Build(
            command.Operator,
            ScribeOperatorAudit.EventMappingUpdated,
            ScribeOperatorAudit.EventMappingResource,
            mapping.Id.ToString(),
            CreateEventTemplateMappingHandler.Snapshot(mapping),
            new
            {
                eventKey = mapping.EventKey.Value,
                templateKey = templateKeyResult.Value.Value,
                priority = command.Priority,
                enabled = command.Enabled,
            },
            mapping.TenantId
        );
        if (audit.IsFailure)
            return Result.Failure<EventTemplateMappingResponse>(audit.Error);

        var rebindResult = mapping.Rebind(templateKeyResult.Value, command.Priority, command.Enabled, DateTime.UtcNow);
        if (rebindResult.IsFailure)
            return Result.Failure<EventTemplateMappingResponse>(rebindResult.Error);

        await unitOfWork.SaveChangesAsync(ct);
        await ScribeOperatorAudit.PublishAsync(bus, audit.Value);
        return Result.Success(EventTemplateMappingMapper.ToResponse(mapping));
    }
}
