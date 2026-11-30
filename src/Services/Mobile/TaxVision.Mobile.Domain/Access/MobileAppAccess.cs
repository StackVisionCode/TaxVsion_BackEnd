using BuildingBlocks.Domain;

namespace TaxVision.Mobile.Domain.Access;

/// <summary>
/// Proyección local del derecho de la oficina a la app del cliente (<c>access.client_mobile</c>), con la misma regla que
/// Auth: clave ausente = heredado (incluida); al perderla se fija la fecha del evento y empieza la gracia; una revisión
/// vieja no pisa; una suscripción sin acceso no es una pérdida comercial. Mobile es dueño de la regla de gracia.
/// </summary>
public sealed class MobileAppAccess : TenantEntity
{
    public const string EntitlementKey = "access.client_mobile";
    public const int GraceDays = 30;

    private MobileAppAccess() { }

    /// <summary>Valor de la foto; null = la foto no trae la clave (heredado).</summary>
    public bool? ClientMobileAccess { get; private set; }

    /// <summary>Cuándo pasó de incluida a no incluida (hora del evento); se borra al volver.</summary>
    public DateTime? LostAtUtc { get; private set; }

    public long RevisionNumber { get; private set; }
    public DateTime UpdatedAtUtc { get; private set; }

    public static MobileAppAccess Create(Guid tenantId, DateTime nowUtc)
    {
        var access = new MobileAppAccess { Id = Guid.NewGuid(), UpdatedAtUtc = nowUtc };
        access.SetTenant(tenantId);
        return access;
    }

    /// <summary>Aplica la foto de derechos. Devuelve false si la revisión es más vieja que la guardada.</summary>
    public bool ApplyEntitlement(
        bool? clientMobileAccess,
        long revisionNumber,
        bool subscriptionGrantsAccess,
        DateTime occurredOnUtc,
        DateTime nowUtc
    )
    {
        if (revisionNumber < RevisionNumber)
            return false;
        RevisionNumber = revisionNumber;
        UpdatedAtUtc = nowUtc;
        // La facturación gana: una suspensión apaga la foto, pero no empieza una gracia.
        if (!subscriptionGrantsAccess)
            return true;

        // Primera foto (revisión 1): oficina nueva, nunca tuvo la app; no hay pérdida ni gracia.
        var wasIncluded = revisionNumber > 1 && (ClientMobileAccess ?? true);
        var isIncluded = clientMobileAccess ?? true;
        if (wasIncluded && !isIncluded)
            LostAtUtc = occurredOnUtc;
        else if (isIncluded)
            LostAtUtc = null;
        ClientMobileAccess = clientMobileAccess;
        return true;
    }

    public MobileAppAccessState Resolve(DateTime nowUtc)
    {
        if (ClientMobileAccess != false)
            return MobileAppAccessState.Allowed;
        if (LostAtUtc is null)
            return new MobileAppAccessState(MobileAppAccessStatus.NotIncluded, null, null);
        var graceEnds = LostAtUtc.Value.AddDays(GraceDays);
        return nowUtc < graceEnds
            ? new MobileAppAccessState(MobileAppAccessStatus.Grace, LostAtUtc, graceEnds)
            : new MobileAppAccessState(MobileAppAccessStatus.NotIncluded, LostAtUtc, null);
    }
}
