using BuildingBlocks.Entitlements;
using TaxVision.Subscription.Domain.Entitlements;

namespace TaxVision.Subscription.Domain.Plans;

/// <summary>
/// Clave <c>email.max_connected_mailboxes</c> (COM-011). La cuenta y la hace cumplir Connectors con su libro. Valor de
/// plataforma ilimitado: desplegar no le pone tope a nadie; los valores por plan los fija la revisión de catálogo.
/// </summary>
public static class MailboxEntitlementCatalog
{
    public const string MaxConnectedMailboxes = "email.max_connected_mailboxes";

    public static IReadOnlyList<string> Keys { get; } = [MaxConnectedMailboxes];

    public static IReadOnlyCollection<EntitlementSeed> Defaults { get; } =
    [new(MaxConnectedMailboxes, EntitlementValueType.Int, EntitlementValue.UnlimitedLiteral)];
}
