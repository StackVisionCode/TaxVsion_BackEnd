namespace TaxVision.Connectors.Infrastructure.Providers.Watch;

/// <summary>Tema de Pub/Sub de la configuración, ej. "projects/taxoffix/topics/gmail-push". Se copia a la app guardada al arrancar.</summary>
public sealed class GmailWatchOptions
{
    public const string SectionName = "Connectors:Watch:Gmail";

    public string TopicName { get; set; } = string.Empty;
}
