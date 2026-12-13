using BuildingBlocks.Domain;

namespace TaxVision.Postmaster.Domain.Feedback;

/// <summary>
/// D-56 (CA-12): si la oficina guarda aperturas y clics de sus correos. Encendido por defecto (sin fila = encendido).
/// Apagado, no se guarda nada de eso; las bajas y los rebotes se siguen guardando.
/// </summary>
public sealed class EngagementTrackingSetting
{
    private EngagementTrackingSetting() { }

    public Guid TenantId { get; private set; }
    public bool Enabled { get; private set; }

    [UserReference(UserReferenceKind.Provenance, Note = "Administrador que cambió el interruptor.")]
    public Guid UpdatedByUserId { get; private set; }
    public DateTime UpdatedAtUtc { get; private set; }

    public static EngagementTrackingSetting Create(Guid tenantId, Guid byUserId, DateTime nowUtc) =>
        new()
        {
            TenantId = tenantId,
            Enabled = true,
            UpdatedByUserId = byUserId,
            UpdatedAtUtc = nowUtc,
        };

    public void Change(bool enabled, Guid byUserId, DateTime nowUtc)
    {
        Enabled = enabled;
        UpdatedByUserId = byUserId;
        UpdatedAtUtc = nowUtc;
    }
}
