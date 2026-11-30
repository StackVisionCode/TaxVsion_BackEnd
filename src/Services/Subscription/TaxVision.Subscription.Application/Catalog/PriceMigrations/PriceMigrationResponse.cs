namespace TaxVision.Subscription.Application.Catalog.PriceMigrations;

/// <summary>Estado de la migración de precio y el resultado por oficina.</summary>
public sealed record PriceMigrationResponse(
    Guid Id,
    string ConceptKind,
    Guid ConceptId,
    string ConceptCode,
    string ConceptName,
    Guid ToEditionId,
    int ToEditionVersion,
    int NoticeDays,
    string Reason,
    string Status,
    DateTime CreatedAtUtc,
    DateTime? CompletedAtUtc,
    DateTime? CancelledAtUtc,
    IReadOnlyDictionary<string, int> Counts,
    IReadOnlyList<PriceMigrationOfficeResponse> Offices
);
