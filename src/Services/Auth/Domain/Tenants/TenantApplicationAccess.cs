namespace TaxVision.Auth.Domain.Tenants;

/// <summary>
/// Derecho de la oficina a cada aplicación (claves <c>access.*</c>) con su fecha de pérdida. Nulo = la foto no trae
/// la clave: las dos del cliente se heredan abiertas y la app del CRM cerrada (03 §6.3). Solo la app del cliente
/// tiene gracia (APP-014, APP-015).
/// </summary>
public sealed record TenantApplicationAccess(
    bool? ClientPortal,
    bool? ClientMobile,
    bool? CrmMobile,
    DateTime? ClientPortalLostAtUtc,
    DateTime? ClientMobileLostAtUtc,
    DateTime? CrmMobileLostAtUtc
)
{
    public const int ClientMobileGraceDays = 30;

    public static readonly TenantApplicationAccess Inherited = new(null, null, null, null, null, null);

    /// <summary>Valor heredado cuando la foto no trae la clave.</summary>
    public static bool InheritedValue(ClientApplication application) => application != ClientApplication.CrmMobile;

    public ApplicationAccessStatus Resolve(ClientApplication application, DateTime nowUtc) =>
        application switch
        {
            ClientApplication.ClientPortal => Without(ClientPortal ?? true),
            ClientApplication.ClientMobile => WithGrace(ClientMobile ?? true, ClientMobileLostAtUtc, nowUtc),
            ClientApplication.CrmMobile => Without(CrmMobile ?? false),
            _ => ApplicationAccessStatus.Allowed,
        };

    private static ApplicationAccessStatus Without(bool allowed) =>
        allowed ? ApplicationAccessStatus.Allowed : ApplicationAccessStatus.NotIncluded;

    // Gracia calculada desde la pérdida: sin estado guardado ni job de transición.
    private static ApplicationAccessStatus WithGrace(bool allowed, DateTime? lostAtUtc, DateTime nowUtc)
    {
        if (allowed)
            return ApplicationAccessStatus.Allowed;
        if (lostAtUtc is not { } lostAt)
            return ApplicationAccessStatus.NotIncluded;
        var graceEnds = lostAt.AddDays(ClientMobileGraceDays);
        return nowUtc < graceEnds
            ? new ApplicationAccessStatus(ApplicationAccessState.Grace, graceEnds)
            : ApplicationAccessStatus.NotIncluded;
    }
}
