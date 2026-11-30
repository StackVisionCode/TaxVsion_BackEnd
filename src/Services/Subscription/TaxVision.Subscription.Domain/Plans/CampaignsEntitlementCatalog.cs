using System.Globalization;
using TaxVision.Subscription.Domain.Entitlements;

namespace TaxVision.Subscription.Domain.Plans;

/// <summary>
/// Claves <c>campaigns.*</c> (CMP-013/018): destinatarios de Push e In-App por mes y campañas gratuitas simultáneas.
/// No se compran ni se facturan; el valor de plataforma es el de Enterprise y rige para las ediciones que no las
/// definen. Los valores por plan los pone <c>CampaignsFreeChannelQuotasRevision</c>.
/// </summary>
public static class CampaignsEntitlementCatalog
{
    public const string PushRecipientsPerPeriod = "campaigns.push_recipients_per_period";
    public const string InAppRecipientsPerPeriod = "campaigns.inapp_recipients_per_period";
    public const string MaxConcurrentFreeRuns = "campaigns.max_concurrent_free_runs";

    public static IReadOnlyList<string> Keys { get; } =
    [PushRecipientsPerPeriod, InAppRecipientsPerPeriod, MaxConcurrentFreeRuns];

    public static IReadOnlyCollection<EntitlementSeed> Defaults { get; } = For(recipients: 100_000, concurrentRuns: 2);

    /// <summary>Las tres claves con los valores de un plan.</summary>
    public static IReadOnlyCollection<EntitlementSeed> For(int recipients, int concurrentRuns) =>
        [
            Int(PushRecipientsPerPeriod, recipients),
            Int(InAppRecipientsPerPeriod, recipients),
            Int(MaxConcurrentFreeRuns, concurrentRuns),
        ];

    private static EntitlementSeed Int(string key, int value) =>
        new(key, EntitlementValueType.Int, value.ToString(CultureInfo.InvariantCulture));
}
