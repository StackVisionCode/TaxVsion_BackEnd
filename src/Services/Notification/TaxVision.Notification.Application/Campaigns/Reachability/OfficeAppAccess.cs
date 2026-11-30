namespace TaxVision.Notification.Application.Campaigns.Reachability;

/// <summary>Acceso comercial de la oficina a cada aplicación del cliente.</summary>
public sealed record OfficeAppAccess(bool Portal, bool Mobile)
{
    public bool Any => Portal || Mobile;
}
