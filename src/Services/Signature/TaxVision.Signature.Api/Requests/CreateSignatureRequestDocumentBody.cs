namespace TaxVision.Signature.Api.Requests;

// FooterMode: "Compact" o "None"; null = heredar (plantilla, formulario detectado, oficina, plataforma).
public sealed record CreateSignatureRequestDocumentBody(
    Guid OriginalFileId,
    string Title,
    string? Note = null,
    string? FooterMode = null
);
