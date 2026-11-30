using BuildingBlocks.Entitlements;
using TaxVision.Campaigns.Domain.Campaigns;

namespace TaxVision.Campaigns.Domain.FreeChannels;

/// <summary>
/// Valores efectivos de la oficina para Push e In-App: <c>mín(foto ?? plataforma, máximo técnico)</c>, nunca ilimitado
/// (CMP-018). <see cref="PeriodAnchorUtc"/> = inicio del período de la suscripción (ancla del mes de la cuota).
/// </summary>
public sealed record FreeChannelEntitlements(
    long PushRecipients,
    long InAppRecipients,
    int MaxConcurrentRuns,
    DateTime? PeriodAnchorUtc
)
{
    public static FreeChannelEntitlements Platform { get; } =
        new(
            FreeChannelEntitlementKeys.PlatformRecipientsPerPeriod,
            FreeChannelEntitlementKeys.PlatformRecipientsPerPeriod,
            FreeChannelEntitlementKeys.PlatformMaxConcurrentRuns,
            null
        );

    /// <summary>Lee la foto proyectada; sin la clave o con un valor ilegible rige el de plataforma.</summary>
    public static FreeChannelEntitlements Resolve(IReadOnlyDictionary<string, string>? values, DateTime? anchorUtc) =>
        new(
            Effective(values, FreeChannelEntitlementKeys.PushRecipientsPerPeriod, Platform.PushRecipients),
            Effective(values, FreeChannelEntitlementKeys.InAppRecipientsPerPeriod, Platform.InAppRecipients),
            (int)Effective(values, FreeChannelEntitlementKeys.MaxConcurrentFreeRuns, Platform.MaxConcurrentRuns),
            anchorUtc
        );

    /// <summary>Destinatarios del mes del canal; 0 si el canal no tiene cuota gratuita.</summary>
    public long RecipientsFor(CampaignChannel channel) =>
        channel switch
        {
            CampaignChannel.Push => PushRecipients,
            CampaignChannel.InApp => InAppRecipients,
            _ => 0,
        };

    // Ilimitado no se admite en estas claves: se toma el máximo técnico.
    private static long Effective(IReadOnlyDictionary<string, string>? values, string key, long platform)
    {
        var max = EntitlementKeyRegistry.Find(key)?.TechnicalMax ?? platform;
        if (values is null || !values.TryGetValue(key, out var raw))
            return Math.Min(platform, max);

        var parsed = EntitlementValue.Parse(raw);
        if (parsed.IsFailure)
            return Math.Min(platform, max);
        return parsed.Value switch
        {
            { State: EntitlementValueState.Unlimited } => max,
            { State: EntitlementValueState.Limited, Limit: { } limit } => Math.Clamp(limit, 0, max),
            _ => Math.Min(platform, max),
        };
    }
}
