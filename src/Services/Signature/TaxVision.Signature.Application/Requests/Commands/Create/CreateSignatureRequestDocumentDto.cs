using TaxVision.Signature.Domain.Requests;

namespace TaxVision.Signature.Application.Requests.Commands.Create;

// FooterMode null = heredar.
public sealed record CreateSignatureRequestDocumentDto(
    Guid OriginalFileId,
    string Title,
    string? Note,
    FooterMode? FooterMode = null
);
