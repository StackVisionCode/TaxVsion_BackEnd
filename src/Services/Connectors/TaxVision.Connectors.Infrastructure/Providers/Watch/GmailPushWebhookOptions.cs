namespace TaxVision.Connectors.Infrastructure.Providers.Watch;

/// <summary>
/// Audiencia de la configuración para el JWT que Pub/Sub firma en cada push. Se copia a la app guardada al arrancar;
/// sin ninguna audiencia conocida el webhook rechaza todo fuera de Development (CON-12).
/// </summary>
public sealed class GmailPushWebhookOptions
{
    public const string SectionName = "Connectors:Webhooks:GmailPush";

    public string ExpectedAudience { get; set; } = string.Empty;
}
