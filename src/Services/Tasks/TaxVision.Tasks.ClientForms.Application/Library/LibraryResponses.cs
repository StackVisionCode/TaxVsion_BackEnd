using TaxVision.Tasks.ClientForms.Domain.Templates;

namespace TaxVision.Tasks.ClientForms.Application.Library;

// Tarjeta de la biblioteca para los tenants. LatestVersionNumber es la última versión revisada.
public sealed record LibraryTemplateSummaryResponse(
    string Key,
    string Name,
    string? Description,
    FormPurpose Purpose,
    int LatestVersionNumber
);

// Preview: la definición de la última versión revisada, en solo lectura.
public sealed record LibraryTemplatePreviewResponse(
    string Key,
    string Name,
    string? Description,
    FormPurpose Purpose,
    int VersionNumber,
    string Definition
);

// Plantilla de la plataforma vista por la consola: id, estado de listado y última revisión.
public sealed record PlatformLibraryTemplateResponse(
    Guid TemplateId,
    string Name,
    string? Description,
    FormPurpose Purpose,
    FormTemplateStatus Status,
    int LatestVersionNumber,
    string? LibraryKey,
    bool IsListed,
    int ReviewCount,
    LibraryReviewSummaryResponse? LastReview
);

public sealed record LibraryReviewSummaryResponse(
    int ReviewedVersionNumber,
    string ReviewerRole,
    DateTime ReviewedAtUtc,
    string? Note
);
