namespace TaxVision.Subscription.Application.Catalog.PriceMigrations;

/// <summary>Vista previa de una migración de precio; el token amarra la confirmación a lo que se vio.</summary>
public sealed record PriceMigrationPreview(
    string ConceptKind,
    Guid ConceptId,
    string ConceptCode,
    string ConceptName,
    Guid ToEditionId,
    int ToEditionVersion,
    int NoticeDays,
    IReadOnlyList<PriceMigrationOfficePreview> Offices,
    string PreviewToken
);
