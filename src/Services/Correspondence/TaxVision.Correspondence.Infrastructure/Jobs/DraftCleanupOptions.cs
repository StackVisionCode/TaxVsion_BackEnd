namespace TaxVision.Correspondence.Infrastructure.Jobs;

/// <summary>Fase 16, plan §30 — auto-descarte de <c>Draft</c>s abandonados (nunca enviados ni descartados por el usuario).</summary>
public sealed class DraftCleanupOptions
{
    public const string SectionName = "Correspondence:DraftCleanup";

    /// <summary>CP-02 (D-11): encendido por defecto; empieza en simulación (<see cref="DryRun"/>).</summary>
    public bool Enabled { get; set; } = true;

    public int AbandonedAfterDays { get; set; } = 30;

    public int BatchSize { get; set; } = 200;

    /// <summary>Simulación: cuenta por oficina y lo escribe en el log, sin descartar. Se apaga tras una semana.</summary>
    public bool DryRun { get; set; } = true;
}
