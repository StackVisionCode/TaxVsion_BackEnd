namespace TaxVision.Subscription.Application.Catalog.PriceMigrations;

public sealed record PriceMigrationOfficeResponse(
    Guid TenantId,
    string Outcome,
    string? Detail,
    DateTime? EffectiveAtUtc,
    DateTime? ProcessedAtUtc
);
