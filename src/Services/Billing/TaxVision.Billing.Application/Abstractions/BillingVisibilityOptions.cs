namespace TaxVision.Billing.Application.Abstractions;

// Flag de visibilidad por asignación (si se apaga: todos ven todas las facturas hasta sembrar la
// proyección con la reconciliación). Espejo de Customers:AssignmentVisibility. Encender por entorno.
public sealed class BillingVisibilityOptions
{
    public const string SectionName = "Billing:AssignmentVisibility";

    // F0-01 (SP-01): encendido sin configuración; apagarlo es una decisión explícita.
    public bool Enabled { get; set; } = true;
}
