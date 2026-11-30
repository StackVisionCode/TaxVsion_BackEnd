using BuildingBlocks.Domain;

namespace TaxVision.CloudStorage.Domain.Providers;

/// <summary>
/// Proyección local de «¿esta oficina puede usar External Drive ahora?», alimentada por el cambio de derechos de
/// Subscription. Sin fila = valor de plataforma (True). Idempotente por revisión: una revisión vieja no pisa.
/// </summary>
public sealed class TenantExternalDriveAccess : TenantEntity
{
    private TenantExternalDriveAccess() { }

    public bool Entitled { get; private set; }

    /// <summary>Por qué no tiene el derecho; null con derecho.</summary>
    public CloudConnectionStateReason? DenialReason { get; private set; }
    public long RevisionNumber { get; private set; }
    public DateTime UpdatedAtUtc { get; private set; }

    public static TenantExternalDriveAccess Create(
        Guid tenantId,
        long revisionNumber,
        bool entitled,
        CloudConnectionStateReason? denialReason,
        DateTime nowUtc
    )
    {
        var access = new TenantExternalDriveAccess { Id = tenantId, RevisionNumber = long.MinValue };
        access.SetTenant(tenantId);
        access.Apply(revisionNumber, entitled, denialReason, nowUtc);
        return access;
    }

    /// <summary>Aplica el derecho si la revisión no es más vieja. Devuelve false si la descarta.</summary>
    public bool Apply(long revisionNumber, bool entitled, CloudConnectionStateReason? denialReason, DateTime nowUtc)
    {
        if (revisionNumber < RevisionNumber)
            return false;
        RevisionNumber = revisionNumber;
        Entitled = entitled;
        DenialReason = entitled ? null : denialReason;
        UpdatedAtUtc = DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc);
        return true;
    }
}
