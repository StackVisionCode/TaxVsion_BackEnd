using TaxVision.Signature.Domain.Requests;

namespace TaxVision.Signature.Application.Templates.Commands.AddDocument;

// FooterMode null = heredar.
public sealed record AddTemplateDocumentCommand(
    Guid TenantId,
    Guid TemplateId,
    Guid FileId,
    string Title,
    FooterMode? FooterMode = null
);

public sealed record TemplateDocumentCreatedResponse(Guid Id, int Order, Guid FileId, string Title);
