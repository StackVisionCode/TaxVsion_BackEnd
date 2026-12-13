namespace TaxVision.Connectors.Infrastructure.Jobs;

/// <summary>Fase 11 — retention de <c>ProviderConnectionAuditLog</c> (90 días). F2-03 (CN-09, D-41): encendida por defecto.</summary>
public sealed class ConnectorsRetentionOptions
{
    public const string SectionName = "Connectors:Retention";

    public bool Enabled { get; set; } = true;
    public int RetentionDays { get; set; } = 90;
    public int BatchSize { get; set; } = 500;
}
