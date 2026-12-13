using TaxVision.Scribe.Domain.Templates;

namespace TaxVision.Scribe.Application.Templates.Seed;

/// <summary>
/// CP-11: aviso a los operadores con <c>platform.system.health.read</c> cuando la purga de una oficina cerrada se
/// estanca (se agotaron los reintentos). Solo la oficina, los servicios sin acuse y los intentos. Plantilla de sistema.
/// </summary>
public static partial class NotificationTemplateSeedSource
{
    /// <summary>v63 (por plantilla): plantilla nueva.</summary>
    private const int TenantPurgeStalledVersion = 63;

    private static NotificationTemplateSeed TenantPurgeStalled { get; } =
        new(
            EventKey: "platform.tenant_purge_stalled.v1",
            TemplateKey: "platform.tenant_purge_stalled",
            Name: "Platform — Office purge stalled",
            Subject: "An office purge stalled",
            Html: WalletShell(
                NoticeHeader("Operations", "#B42318", "An office purge stalled"),
                WalletParagraph(
                    "The purge of a closed office stopped after {{ attempts }} attempts: some services never confirmed it. Their data for this office may still be there."
                ),
                WalletDetails(
                    WalletRow("Office", "{{ office_id }}"),
                    WalletRow("Pending services", "{{ pending_services }}"),
                    WalletRow("Stalled", "{{ stalled_at }}")
                ),
                WalletParagraph(
                    "Check those services and their dead-letter queue, then review the purge report of the office in the console."
                ),
                "{% if console_url %}" + WalletButton("{{ console_url }}", "Open the office") + "{% endif %}",
                WalletNote("You're receiving this because you're a platform operator on {{ product_name }}.")
            ),
            Variables:
            [
                ("office_id", VariableType.String, true, null, "Id de la oficina cuya purga se estancó."),
                ("pending_services", VariableType.String, true, null, "Servicios sin acuse, separados por coma."),
                ("attempts", VariableType.Number, true, null, "Intentos hechos antes de estancarse."),
                ("stalled_at", VariableType.Date, true, null, "Instante tipado en que se estancó."),
                (
                    "console_url",
                    VariableType.Url,
                    false,
                    null,
                    "La oficina en la consola de plataforma; sin ella el correo sale sin botón."
                ),
                NoticeProductName,
            ],
            ContentVersion: TenantPurgeStalledVersion
        );
}
