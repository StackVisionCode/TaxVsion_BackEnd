using TaxVision.Auth.Domain.Platform;

namespace TaxVision.Auth.Application.Platform.Incidents;

/// <summary>Fila de la lista: totales, sin el detalle por oficina ni los avisos.</summary>
public sealed record SecurityIncidentSummary(
    Guid Id,
    string Title,
    DateTime DiscoveredAtUtc,
    SecurityIncidentSeverity Severity,
    SecurityIncidentDataEncryption DataEncryption,
    SecurityIncidentStatus Status,
    int OfficeCount,
    long TotalAffected,
    bool FtcNoticeRequired,
    DateTime FtcDeadlineUtc,
    DateTime? ClosedAtUtc
)
{
    public static SecurityIncidentSummary From(SecurityIncident incident) =>
        new(
            incident.Id,
            incident.Title,
            incident.DiscoveredAtUtc,
            incident.Severity,
            incident.DataEncryption,
            incident.Status,
            incident.Offices.Count,
            incident.TotalAffected,
            incident.FtcNoticeRequired,
            incident.FtcDeadlineUtc,
            incident.ClosedAtUtc
        );
}

public sealed record SecurityIncidentOfficeItem(
    Guid OfficeTenantId,
    IReadOnlyDictionary<string, int> AffectedByState,
    int TotalAffected,
    DateTime? NoticeRequestedAtUtc,
    string? NoNoticeReason
);

public sealed record SecurityIncidentNoticeItem(
    Guid Id,
    SecurityIncidentNoticeKind Kind,
    DateTime SentAtUtc,
    string? Reference,
    Guid? OfficeTenantId,
    Guid RecordedByUserId,
    DateTime RecordedAtUtc
);

/// <summary>Detalle con el aviso a la FTC y su plazo derivados.</summary>
public sealed record SecurityIncidentDetail(
    Guid Id,
    string Title,
    DateTime DiscoveredAtUtc,
    SecurityIncidentSeverity Severity,
    SecurityIncidentDataEncryption DataEncryption,
    SecurityIncidentStatus Status,
    long TotalAffected,
    bool FtcNoticeRequired,
    DateTime FtcDeadlineUtc,
    string? ClosingSummary,
    DateTime? ClosedAtUtc,
    Guid RecordedByUserId,
    DateTime CreatedAtUtc,
    IReadOnlyList<SecurityIncidentOfficeItem> Offices,
    IReadOnlyList<SecurityIncidentNoticeItem> Notices
)
{
    public static SecurityIncidentDetail From(SecurityIncident incident) =>
        new(
            incident.Id,
            incident.Title,
            incident.DiscoveredAtUtc,
            incident.Severity,
            incident.DataEncryption,
            incident.Status,
            incident.TotalAffected,
            incident.FtcNoticeRequired,
            incident.FtcDeadlineUtc,
            incident.ClosingSummary,
            incident.ClosedAtUtc,
            incident.RecordedByUserId,
            incident.CreatedAtUtc,
            incident
                .Offices.Select(office => new SecurityIncidentOfficeItem(
                    office.OfficeTenantId,
                    office.AffectedByState.Counts,
                    office.AffectedByState.Total,
                    office.NoticeRequestedAtUtc,
                    office.NoNoticeReason
                ))
                .ToList(),
            incident
                .Notices.OrderBy(notice => notice.SentAtUtc)
                .Select(notice => new SecurityIncidentNoticeItem(
                    notice.Id,
                    notice.Kind,
                    notice.SentAtUtc,
                    notice.Reference,
                    notice.OfficeTenantId,
                    notice.RecordedByUserId,
                    notice.RecordedAtUtc
                ))
                .ToList()
        );
}

/// <summary>Filas listas para CSV; el CSV lo escribe la Api.</summary>
public sealed record SecurityIncidentScopeExport(
    IReadOnlyList<string> Headers,
    IReadOnlyList<IReadOnlyList<string?>> Rows,
    string FileName
);
