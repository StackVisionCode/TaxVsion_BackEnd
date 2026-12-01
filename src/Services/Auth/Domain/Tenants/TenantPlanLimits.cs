using BuildingBlocks.Domain;

namespace TaxVision.Auth.Domain.Tenants;

/// <summary>
/// Proyección local de los límites del plan contratado, alimentada por eventos del
/// servicio Subscription. Id = TenantId.
/// </summary>
public sealed class TenantPlanLimits : BaseEntity
{
    private TenantPlanLimits() { }

    public string PlanCode { get; private set; } = default!;
    public int MaxUsers { get; private set; }
    public int MaxPendingInvitations { get; private set; }
    public long StorageQuotaBytes { get; private set; }
    public string EnabledModulesJson { get; private set; } = "[]";
    public bool IsSuspendedForBilling { get; private set; }
    public DateTime UpdatedAtUtc { get; private set; }

    /// <summary>Última revisión de entitlements aplicada; una menor llega tarde y se ignora.</summary>
    public long? LastEntitlementsRevision { get; private set; }

    // Inv. 05: derecho por aplicación (access.*). Nulo = la foto no trae la clave (heredado).
    public bool? ClientPortalAccess { get; private set; }
    public bool? ClientMobileAccess { get; private set; }
    public bool? CrmMobileAccess { get; private set; }
    public DateTime? ClientPortalAccessLostAtUtc { get; private set; }
    public DateTime? ClientMobileAccessLostAtUtc { get; private set; }
    public DateTime? CrmMobileAccessLostAtUtc { get; private set; }

    /// <summary>Inv. 08 F4: clientes con acceso (portal o app) que admite el plan; null = sin tope (sin dato o ilimitado).</summary>
    public int? MaxPortalAccounts { get; private set; }

    public TenantApplicationAccess ApplicationAccess =>
        new(
            ClientPortalAccess,
            ClientMobileAccess,
            CrmMobileAccess,
            ClientPortalAccessLostAtUtc,
            ClientMobileAccessLostAtUtc,
            CrmMobileAccessLostAtUtc
        );

    public static TenantPlanLimits Create(
        Guid tenantId,
        string planCode,
        int maxUsers,
        int maxPendingInvitations,
        long storageQuotaBytes,
        string enabledModulesJson
    ) =>
        new()
        {
            Id = tenantId,
            PlanCode = planCode,
            MaxUsers = maxUsers,
            MaxPendingInvitations = maxPendingInvitations,
            StorageQuotaBytes = storageQuotaBytes,
            EnabledModulesJson = enabledModulesJson,
            UpdatedAtUtc = DateTime.UtcNow,
        };

    /// <summary>
    /// Aplica los límites de una revisión de entitlements. Una revisión menor que la ya aplicada llega tarde y se
    /// ignora (devuelve false): sin esto, un evento viejo bajaba usuarios o almacenamiento a un valor anterior.
    /// La misma revisión se vuelve a aplicar (idempotente).
    /// </summary>
    public bool ApplyRevision(
        long revision,
        string planCode,
        int maxUsers,
        int maxPendingInvitations,
        long storageQuotaBytes,
        string enabledModulesJson,
        bool suspendedForBilling
    )
    {
        if (LastEntitlementsRevision is { } applied && revision < applied)
            return false;

        Apply(planCode, maxUsers, maxPendingInvitations, storageQuotaBytes, enabledModulesJson);
        SetSuspendedForBilling(suspendedForBilling);
        LastEntitlementsRevision = revision;
        return true;
    }

    /// <summary>
    /// Aplica las tres claves <c>access.*</c>. Pasar de permitido (o heredado abierto) a <c>false</c> fecha la pérdida
    /// con la hora del evento, así Auth y Mobile calculan la misma gracia; volver a permitido la borra. Devuelve las
    /// aplicaciones perdidas en esta llamada. En la primera foto de la oficina no hay pérdida: nunca tuvo la app.
    /// </summary>
    public IReadOnlyList<ClientApplication> ApplyApplicationAccess(
        bool? clientPortal,
        bool? clientMobile,
        bool? crmMobile,
        DateTime occurredOnUtc,
        bool firstSnapshot = false
    )
    {
        var lost = new List<ClientApplication>();
        ClientPortalAccessLostAtUtc = NextLoss(
            ClientApplication.ClientPortal,
            ClientPortalAccess,
            clientPortal,
            ClientPortalAccessLostAtUtc,
            occurredOnUtc,
            firstSnapshot,
            lost
        );
        ClientMobileAccessLostAtUtc = NextLoss(
            ClientApplication.ClientMobile,
            ClientMobileAccess,
            clientMobile,
            ClientMobileAccessLostAtUtc,
            occurredOnUtc,
            firstSnapshot,
            lost
        );
        CrmMobileAccessLostAtUtc = NextLoss(
            ClientApplication.CrmMobile,
            CrmMobileAccess,
            crmMobile,
            CrmMobileAccessLostAtUtc,
            occurredOnUtc,
            firstSnapshot,
            lost
        );
        ClientPortalAccess = clientPortal;
        ClientMobileAccess = clientMobile;
        CrmMobileAccess = crmMobile;
        UpdatedAtUtc = DateTime.UtcNow;
        return lost;
    }

    // Fecha de pérdida tras el cambio: se fija al perder, se conserva mientras siga sin acceso y se borra al volver.
    private static DateTime? NextLoss(
        ClientApplication application,
        bool? current,
        bool? incoming,
        DateTime? lostAtUtc,
        DateTime occurredOnUtc,
        bool firstSnapshot,
        List<ClientApplication> lost
    )
    {
        var inherited = TenantApplicationAccess.InheritedValue(application);
        if ((incoming ?? inherited) || firstSnapshot)
            return null;
        if (!(current ?? inherited))
            return lostAtUtc;
        lost.Add(application);
        return occurredOnUtc;
    }

    public void Apply(
        string planCode,
        int maxUsers,
        int maxPendingInvitations,
        long storageQuotaBytes,
        string enabledModulesJson
    )
    {
        PlanCode = planCode;
        MaxUsers = maxUsers;
        MaxPendingInvitations = maxPendingInvitations;
        StorageQuotaBytes = storageQuotaBytes;
        EnabledModulesJson = enabledModulesJson;
        UpdatedAtUtc = DateTime.UtcNow;
    }

    /// <summary>Fija el cupo de clientes con acceso de la revisión aplicada. Bajarlo nunca corta a nadie.</summary>
    public void ApplyPortalAccountLimit(int? maxPortalAccounts)
    {
        MaxPortalAccounts = maxPortalAccounts;
        UpdatedAtUtc = DateTime.UtcNow;
    }

    public void SetMaxUsers(int maxUsers)
    {
        MaxUsers = maxUsers;
        UpdatedAtUtc = DateTime.UtcNow;
    }

    public void SetSuspendedForBilling(bool suspended)
    {
        IsSuspendedForBilling = suspended;
        UpdatedAtUtc = DateTime.UtcNow;
    }
}
