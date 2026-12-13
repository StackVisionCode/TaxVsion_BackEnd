namespace TaxVision.Signature.Application.Abstractions;

// Flag de visibilidad por asignación (si se apaga: todos ven todas las solicitudes hasta sembrar la
// proyección con la reconciliación). Espejo de Customers:AssignmentVisibility. Encender por entorno.
public sealed class SignatureVisibilityOptions
{
    public const string SectionName = "Signature:AssignmentVisibility";

    // F0-01 (SP-01): encendido sin configuración; apagarlo es una decisión explícita.
    public bool Enabled { get; set; } = true;
}
