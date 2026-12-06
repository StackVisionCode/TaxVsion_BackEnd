namespace TaxVision.Auth.Application.Platform.Incidents;

/// <summary>Acciones del registro de incidentes en la auditoría de plataforma. Ni el título ni el resumen viajan.</summary>
public static class SecurityIncidentAudit
{
    public const string Resource = "SecurityIncident";

    public const string Recorded = "security_incident.recorded";
    public const string ScopeUpdated = "security_incident.scope_updated";
    public const string StatusChanged = "security_incident.status_changed";
    public const string OfficeNoticesRequested = "security_incident.office_notices_requested";
    public const string NoticeRecorded = "security_incident.notice_recorded";
    public const string Closed = "security_incident.closed";
    public const string Exported = "security_incident.exported";
}
