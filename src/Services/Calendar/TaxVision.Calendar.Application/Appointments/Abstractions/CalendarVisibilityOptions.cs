namespace TaxVision.Calendar.Application.Appointments.Abstractions;

// Flag de visibilidad por asignación (si se apaga: todos ven todas las citas hasta sembrar la proyección
// con la reconciliación). Espejo de Customers:AssignmentVisibility. Encender por entorno tras sembrar.
public sealed class CalendarVisibilityOptions
{
    public const string SectionName = "Calendar:AssignmentVisibility";

    // F0-01 (SP-01): encendido sin configuración; apagarlo es una decisión explícita.
    public bool Enabled { get; set; } = true;
}
