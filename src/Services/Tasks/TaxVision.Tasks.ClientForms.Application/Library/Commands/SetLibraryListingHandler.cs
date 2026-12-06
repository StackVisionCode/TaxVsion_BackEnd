using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using BuildingBlocks.Tenancy;
using TaxVision.Tasks.ClientForms.Application.Common;
using TaxVision.Tasks.ClientForms.Application.Common.Abstractions;
using TaxVision.Tasks.ClientForms.Application.Templates.Abstractions;
using TaxVision.Tasks.ClientForms.Application.Templates.Responses;
using TaxVision.Tasks.ClientForms.Domain.Audit;
using TaxVision.Tasks.ClientForms.Domain.Templates;
using Wolverine;

namespace TaxVision.Tasks.ClientForms.Application.Library.Commands;

public sealed record SetLibraryListingCommand(
    Guid ByUserId,
    Guid TemplateId,
    string LibraryKey,
    bool IsListed,
    PlatformOperatorStamp? Operator = null
);

public static class SetLibraryListingHandler
{
    public static async Task<Result<FormTemplateDetailResponse>> Handle(
        SetLibraryListingCommand command,
        IFormTemplateRepository templates,
        IFormTemplateVersionRepository versions,
        IFormAuditLog audit,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var found = await templates.GetByIdAsync(PlatformTenant.Id, command.TemplateId, ct);
        if (found.IsFailure)
            return Result.Failure<FormTemplateDetailResponse>(found.Error);
        // V2-F2-L12: se arma antes de cambiar (Wolverine guarda aunque el handler falle).
        var record = OperatorRecord(command, found.Value);
        if (record.IsFailure)
            return Result.Failure<FormTemplateDetailResponse>(record.Error);
        var outcome = command.IsListed
            ? found.Value.ListInLibrary(command.LibraryKey, PlatformTenant.Id, DateTime.UtcNow)
            : found.Value.UnlistFromLibrary(PlatformTenant.Id);
        if (outcome.IsFailure)
            return Result.Failure<FormTemplateDetailResponse>(outcome.Error);
        var action = command.IsListed ? FormAuditAction.LibraryListed : FormAuditAction.LibraryUnlisted;
        audit.Record(PlatformTenant.Id, found.Value.Id, null, action, command.ByUserId);
        await unitOfWork.SaveChangesAsync(ct);
        await ClientFormsOperatorAudit.PublishAsync(bus, record.Value);
        var published = await versions.ListAsync(PlatformTenant.Id, found.Value.Id, ct);
        return Result.Success(
            FormTemplateDetailResponse.From(
                found.Value,
                published.Select(FormTemplateVersionSummaryResponse.From).ToArray()
            )
        );
    }

    private static Result<PlatformOperatorActionRecordedIntegrationEvent?> OperatorRecord(
        SetLibraryListingCommand command,
        FormTemplate template
    ) =>
        ClientFormsOperatorAudit.Build(
            command.Operator,
            command.IsListed ? ClientFormsOperatorAudit.LibraryListed : ClientFormsOperatorAudit.LibraryUnlisted,
            ClientFormsOperatorAudit.LibraryTemplateResource,
            template.Id.ToString(),
            before: new { isListed = template.IsLibraryListed, libraryKey = template.LibraryKey },
            after: new
            {
                isListed = command.IsListed,
                libraryKey = command.IsListed ? command.LibraryKey?.Trim() : template.LibraryKey,
            }
        );
}
