namespace TaxVision.Campaigns.Application.Runs.Audience;

// Flag de visibilidad por asignación (si se apaga: una campaña con audiencia "Clients" alcanza a TODOS
// los clientes activos, comportamiento actual, hasta sembrar la proyección con la reconciliación). Espejo de
// Customers:AssignmentVisibility. Con el flag ON, un empleado que NO ve todo (customers.view_all) solo puede
// enviar a los clientes ASIGNADOS a él; los runs agendados (actor de sistema) no se restringen.
public sealed class CampaignsVisibilityOptions
{
    public const string SectionName = "Campaigns:AssignmentVisibility";

    // F0-01 (SP-01): encendido sin configuración; apagarlo es una decisión explícita.
    public bool Enabled { get; set; } = true;
}
