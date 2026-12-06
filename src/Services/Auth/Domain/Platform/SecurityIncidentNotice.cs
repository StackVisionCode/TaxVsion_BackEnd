using BuildingBlocks.Domain;
using BuildingBlocks.Tenancy;

namespace TaxVision.Auth.Domain.Platform;

/// <summary>
/// Aviso hecho fuera del sistema (a una oficina, a la FTC u otro) y registrado en el incidente. La referencia es
/// externa y sin datos personales. Solo la crea la raíz; no cambia.
/// </summary>
public sealed class SecurityIncidentNotice : TenantEntity
{
    public const int MaxReferenceLength = 200;

    private SecurityIncidentNotice() { }

    public Guid IncidentId { get; private set; }
    public SecurityIncidentNoticeKind Kind { get; private set; }
    public DateTime SentAtUtc { get; private set; }
    public string? Reference { get; private set; }

    /// <summary>Solo para <see cref="SecurityIncidentNoticeKind.Office"/>: una de las oficinas afectadas.</summary>
    public Guid? OfficeTenantId { get; private set; }

    [UserReference(
        UserReferenceKind.Provenance,
        Note = "PlatformAdmin que registró el aviso; evidencia del incidente."
    )]
    public Guid RecordedByUserId { get; private set; }
    public DateTime RecordedAtUtc { get; private set; }

    internal static SecurityIncidentNotice Create(
        Guid incidentId,
        SecurityIncidentNoticeKind kind,
        DateTime sentAtUtc,
        string? reference,
        Guid? officeTenantId,
        Guid recordedByUserId,
        DateTime now
    )
    {
        var notice = new SecurityIncidentNotice
        {
            IncidentId = incidentId,
            Kind = kind,
            SentAtUtc = sentAtUtc,
            Reference = reference,
            OfficeTenantId = officeTenantId,
            RecordedByUserId = recordedByUserId,
            RecordedAtUtc = now,
        };
        notice.SetTenant(PlatformTenant.Id);
        return notice;
    }
}
