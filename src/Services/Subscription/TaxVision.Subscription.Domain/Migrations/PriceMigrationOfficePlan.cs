namespace TaxVision.Subscription.Domain.Migrations;

/// <summary>Una oficina a mover de precio y, si la vista previa la bloqueó, por qué.</summary>
public sealed record PriceMigrationOfficePlan(Guid TenantId, string? BlockedReason);
