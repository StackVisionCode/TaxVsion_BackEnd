using TaxVision.Scribe.Domain.Templates;

namespace TaxVision.Scribe.Application.Templates.Seed;

/// <summary>
/// V2-F8: alerta de operación a los operadores con <c>platform.system.health.read</c>: mensajes atascados en el
/// outbox, mensajes en dead letters o un job que falla seguido. Solo servicio, problema, conteo y antigüedad; nunca el
/// cuerpo de un mensaje. Plantilla de sistema.
/// </summary>
public static partial class NotificationTemplateSeedSource
{
    /// <summary>v53 (por plantilla): plantilla nueva de la alerta de operación.</summary>
    private const int PlatformOpsAlertVersion = 53;

    private static NotificationTemplateSeed PlatformOpsAlert { get; } =
        new(
            EventKey: "platform.ops_alert.v1",
            TemplateKey: "platform.ops_alert",
            Name: "Platform — Operations alert",
            Subject: "System alert: {{ service }}",
            Html: WalletShell(
                NoticeHeader("Operations", "#B42318", "System alert: {{ service }}"),
                WalletParagraph(
                    "{% if problem == 'outbox_stale' %}Messages from {{ service }} are waiting to be sent longer than expected.{% elsif problem == 'dead_letters' %}Messages in {{ service }} failed and are parked in the dead-letter queue.{% else %}A background job of {{ service }} failed several times in a row.{% endif %}"
                ),
                WalletDetails(
                    WalletRow("Service", "{{ service }}"),
                    "{% if job %}" + WalletRow("Job", "{{ job }}") + "{% endif %}",
                    WalletRow(
                        "{% if problem == 'job_failing' %}Failures in a row{% else %}Messages{% endif %}",
                        "{{ count }}"
                    ),
                    "{% if age_minutes %}" + WalletRow("Oldest", "{{ age_minutes }} min") + "{% endif %}",
                    WalletRow("Detected", "{{ detected_at }}")
                ),
                WalletParagraph(
                    "Review it in System health in the console. Replaying or discarding a message needs a reason and a recent sign-in."
                ),
                "{% if console_url %}" + WalletButton("{{ console_url }}", "Open the console") + "{% endif %}",
                WalletNote(
                    "You're receiving this because you're a platform operator on {{ product_name }}. You get at most one alert per service and problem per hour."
                )
            ),
            Variables:
            [
                ("service", VariableType.String, true, null, "Servicio afectado (cluster del Gateway)."),
                ("problem", VariableType.String, true, null, "Código: outbox_stale, dead_letters o job_failing."),
                ("job", VariableType.String, false, null, "Job que falla (solo job_failing)."),
                ("count", VariableType.Number, true, null, "Mensajes afectados o fallos seguidos del job."),
                ("age_minutes", VariableType.Number, false, null, "Antigüedad del mensaje más viejo, en minutos."),
                ("detected_at", VariableType.Date, true, null, "Instante tipado de la detección."),
                (
                    "console_url",
                    VariableType.Url,
                    false,
                    null,
                    "La consola de plataforma; sin ella el correo sale sin botón."
                ),
                NoticeProductName,
            ],
            ContentVersion: PlatformOpsAlertVersion
        );
}
