using TaxVision.Subscription.Domain.Entitlements;

namespace TaxVision.Subscription.Domain.Plans;

/// <summary>
/// Claves <c>access.*</c> (COM-014b): portal web del cliente, app móvil del cliente y app móvil del CRM. Viajan en la
/// foto con el comportamiento heredado (las tres en True); quien las hace cumplir es la Inv. 05 (Auth y Mobile).
/// </summary>
public static class ApplicationAccessEntitlementCatalog
{
    public const string ClientPortal = "access.client_portal";
    public const string ClientMobile = "access.client_mobile";
    public const string CrmMobile = "access.crm_mobile";

    public static IReadOnlyList<string> Keys { get; } = [ClientPortal, ClientMobile, CrmMobile];

    // "True": mismo formato que el recálculo para las features (bool.ToString()).
    public static IReadOnlyCollection<EntitlementSeed> Defaults { get; } =
    [
        new(ClientPortal, EntitlementValueType.Bool, true.ToString()),
        new(ClientMobile, EntitlementValueType.Bool, true.ToString()),
        new(CrmMobile, EntitlementValueType.Bool, true.ToString()),
    ];
}
