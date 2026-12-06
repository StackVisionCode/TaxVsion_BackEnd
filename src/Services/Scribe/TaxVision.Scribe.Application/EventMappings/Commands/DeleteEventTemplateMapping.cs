using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using TaxVision.Scribe.Application.Platform;
using TaxVision.Scribe.Domain;
using Wolverine;

namespace TaxVision.Scribe.Application.EventMappings.Commands;

public sealed record DeleteEventTemplateMappingCommand(
    Guid Id,
    Guid? TenantId,
    bool IsPlatformAdmin,
    PlatformOperatorStamp? Operator = null
);

public static class DeleteEventTemplateMappingHandler
{
    public static async Task<Result> Handle(
        DeleteEventTemplateMappingCommand command,
        IEventTemplateMappingRepository repository,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var existingResult = await repository.GetByIdAsync(command.Id, ct);
        if (existingResult.IsFailure)
            return Result.Failure(existingResult.Error);

        var mapping = existingResult.Value;

        if (mapping.Scope == TemplateScope.System && !command.IsPlatformAdmin)
            return Result.Failure(
                new Error("EventTemplateMapping.Forbidden", "Only platform administrators can manage system mappings.")
            );

        if (mapping.Scope == TemplateScope.Tenant && mapping.TenantId != command.TenantId && !command.IsPlatformAdmin)
            return Result.Failure(
                new Error("EventTemplateMapping.Forbidden", "This mapping does not belong to your tenant.")
            );

        if (mapping.Scope == TemplateScope.Tenant && !command.IsPlatformAdmin)
            return Result.Failure(EventMappingErrors.TenantMappingsNotAllowed);

        // V2-F2-L09: el registro se arma antes de borrar y sale después de guardar.
        var audit = ScribeOperatorAudit.Build(
            command.Operator,
            ScribeOperatorAudit.EventMappingDeleted,
            ScribeOperatorAudit.EventMappingResource,
            mapping.Id.ToString(),
            CreateEventTemplateMappingHandler.Snapshot(mapping),
            targetTenantId: mapping.TenantId
        );
        if (audit.IsFailure)
            return Result.Failure(audit.Error);

        await repository.RemoveAsync(command.Id, ct);
        await unitOfWork.SaveChangesAsync(ct);
        await ScribeOperatorAudit.PublishAsync(bus, audit.Value);
        return Result.Success();
    }
}
