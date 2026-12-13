namespace TaxVision.Sms.Application.Abstractions;

// Flag de visibilidad por asignación (si se apaga: todos ven todos los SMS hasta sembrar la proyección
// con la reconciliación). Espejo de Customers:AssignmentVisibility. Encender por entorno tras sembrar.
public sealed class SmsVisibilityOptions
{
    public const string SectionName = "Sms:AssignmentVisibility";

    // F0-01 (SP-01): encendido sin configuración; apagarlo es una decisión explícita.
    public bool Enabled { get; set; } = true;
}
