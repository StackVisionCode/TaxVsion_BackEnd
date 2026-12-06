namespace TaxVision.Tenant.Application.Purge;

/// <summary>
/// Purga de oficinas cerradas (sección <c>Tenant:Purge</c>). Decisión del dueño (F5): apagada por defecto. Apagada, el
/// job de retención no publica nada (ni avisos ni solicitudes ni reintentos) y nadie borra; las fechas se siguen
/// calculando al cerrar.
/// </summary>
public sealed class TenantPurgeOptions
{
    public const string SectionName = "Tenant:Purge";

    public bool Enabled { get; set; }

    /// <summary>Espera antes de volver a pedir la purga a los servicios sin acuse.</summary>
    public int RetryAfterHours { get; set; } = 24;

    /// <summary>Intentos (contando el primero) antes de dejar la corrida estancada para revisión.</summary>
    public int MaxAttempts { get; set; } = 5;

    public TimeSpan RetryAfter => TimeSpan.FromHours(RetryAfterHours);

    public bool IsValid() => RetryAfterHours is >= 1 and <= 720 && MaxAttempts is >= 1 and <= 50;
}
