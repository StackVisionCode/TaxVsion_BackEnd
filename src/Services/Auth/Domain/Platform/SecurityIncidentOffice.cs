using BuildingBlocks.Domain;
using BuildingBlocks.Tenancy;

namespace TaxVision.Auth.Domain.Platform;

/// <summary>
/// Oficina afectada por un incidente: solo su id y los conteos por estado. La fila es de la oficina de plataforma
/// (filtro fail-closed); la oficina afectada va en <see cref="OfficeTenantId"/>. Solo la cambia la raíz.
/// </summary>
public sealed class SecurityIncidentOffice : TenantEntity
{
    private SecurityIncidentOffice() { }

    public Guid IncidentId { get; private set; }
    public Guid OfficeTenantId { get; private set; }
    public AffectedCountByState AffectedByState { get; private set; } = AffectedCountByState.Empty;
    public DateTime? NoticeRequestedAtUtc { get; private set; }
    public string? NoNoticeReason { get; private set; }

    /// <summary>Ya se pidió su aviso o hay un motivo para no avisarle.</summary>
    public bool IsSettled => NoticeRequestedAtUtc is not null || NoNoticeReason is not null;

    public bool IsPendingNotice => !IsSettled;

    internal static SecurityIncidentOffice Create(
        Guid incidentId,
        Guid officeTenantId,
        AffectedCountByState counts,
        string? noNoticeReason
    )
    {
        var office = new SecurityIncidentOffice
        {
            IncidentId = incidentId,
            OfficeTenantId = officeTenantId,
            AffectedByState = counts,
            NoNoticeReason = noNoticeReason,
        };
        office.SetTenant(PlatformTenant.Id);
        return office;
    }

    internal void Update(AffectedCountByState counts, string? noNoticeReason)
    {
        AffectedByState = counts;
        NoNoticeReason = noNoticeReason;
    }

    internal void MarkNoticeRequested(DateTime now) => NoticeRequestedAtUtc = now;
}
