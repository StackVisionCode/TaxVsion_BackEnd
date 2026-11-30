using TaxVision.Campaigns.Domain.Campaigns;

namespace TaxVision.Campaigns.Domain.FreeChannels;

/// <summary>
/// Claves de la foto de derechos que Campaigns hace cumplir (CMP-013/018) y sus valores de plataforma: los mismos que
/// el catálogo de Subscription, para las oficinas cuya foto todavía no las trae.
/// </summary>
public static class FreeChannelEntitlementKeys
{
    public const string PushRecipientsPerPeriod = "campaigns.push_recipients_per_period";
    public const string InAppRecipientsPerPeriod = "campaigns.inapp_recipients_per_period";
    public const string MaxConcurrentFreeRuns = "campaigns.max_concurrent_free_runs";

    /// <summary>Destinatarios por canal y mes de las ediciones que no definen la clave.</summary>
    public const long PlatformRecipientsPerPeriod = 100_000;

    /// <summary>Campañas con Push o In-App abiertas a la vez de las ediciones que no definen la clave.</summary>
    public const int PlatformMaxConcurrentRuns = 2;

    /// <summary>Clave de la cuota del canal, o null si el canal no tiene cuota gratuita.</summary>
    public static string? QuotaKeyFor(CampaignChannel channel) =>
        channel switch
        {
            CampaignChannel.Push => PushRecipientsPerPeriod,
            CampaignChannel.InApp => InAppRecipientsPerPeriod,
            _ => null,
        };
}
