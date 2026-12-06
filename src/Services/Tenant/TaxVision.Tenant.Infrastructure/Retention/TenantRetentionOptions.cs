namespace TaxVision.Tenant.Infrastructure.Retention;

/// <summary>
/// Operación del job de retención (sección <c>Tenant:Retention</c>). Las fechas son del dominio; aquí solo cada cuánto
/// corre, el lote y el lock entre réplicas. Lo que publica depende de <c>Tenant:Purge:Enabled</c>.
/// </summary>
public sealed class TenantRetentionOptions
{
    public const string SectionName = "Tenant:Retention";

    public bool Enabled { get; set; } = true;

    /// <summary>Cada hora: correr más de una vez al día no repite avisos (el agregado los anota).</summary>
    public int IntervalMinutes { get; set; } = 60;

    public int BatchSize { get; set; } = 100;

    public int LockTtlMinutes { get; set; } = 30;

    public bool IsValid() =>
        IntervalMinutes is >= 1 and <= 1440 && BatchSize is >= 1 and <= 1000 && LockTtlMinutes is >= 1 and <= 1440;
}
