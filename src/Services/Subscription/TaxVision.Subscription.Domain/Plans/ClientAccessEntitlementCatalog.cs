using System.Globalization;
using TaxVision.Subscription.Domain.Entitlements;

namespace TaxVision.Subscription.Domain.Plans;

/// <summary>
/// Inv. 08 F4 (D2): <c>clients.max_portal_accounts</c>, clientes con acceso al portal web o a la app (un solo cupo).
/// Lo hace cumplir Auth. El valor de plataforma es el de Enterprise (1,000, no ilimitado); Pro y Starter lo fijan en
/// <see cref="CommercialEditionMatrix"/>.
/// </summary>
public static class ClientAccessEntitlementCatalog
{
    public const string MaxPortalAccounts = "clients.max_portal_accounts";
    public const int EnterprisePortalAccounts = 1_000;
    public const int ProPortalAccounts = 500;
    public const int StarterPortalAccounts = 150;

    public static IReadOnlyList<string> Keys { get; } = [MaxPortalAccounts];

    public static IReadOnlyCollection<EntitlementSeed> Defaults { get; } =
    [new(MaxPortalAccounts, EntitlementValueType.Int, EnterprisePortalAccounts.ToString(CultureInfo.InvariantCulture))];
}
