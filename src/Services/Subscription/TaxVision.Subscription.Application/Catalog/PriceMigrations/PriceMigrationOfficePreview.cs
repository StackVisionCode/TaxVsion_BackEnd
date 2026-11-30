namespace TaxVision.Subscription.Application.Catalog.PriceMigrations;

/// <summary>Una oficina en la vista previa: unidades, lo que paga por renovación hoy y con el precio nuevo, desde cuándo
/// (su primera renovación tras el aviso) y si algo lo impide.</summary>
public sealed record PriceMigrationOfficePreview(
    Guid TenantId,
    int Units,
    string Cycle,
    long CurrentAmountCents,
    long NewAmountCents,
    DateTime? EffectiveAtUtc,
    string? BlockedReason
);
