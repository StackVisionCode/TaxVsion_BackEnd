using TaxVision.Scribe.Domain.Templates;

namespace TaxVision.Scribe.Application.Templates.Seed;

/// <summary>
/// V2-F8: alerta de operación a los operadores con <c>platform.system.health.read</c>: mensajes atascados en el
/// outbox, mensajes en dead letters o un job que falla seguido. Solo servicio, problema, conteo y antigüedad; nunca el
/// cuerpo de un mensaje. Plantilla de sistema.
/// </summary>
public static partial class NotificationTemplateSeedSource
{
    /// <summary>v69 (por plantilla): un solo correo con todos los problemas, una vez al día.</summary>
    private const int PlatformOpsAlertVersion = 69;

    private static NotificationTemplateSeed PlatformOpsAlert { get; } =
        new(
            EventKey: "platform.ops_alert.v1",
            TemplateKey: "platform.ops_alert",
            Name: "Platform — Operations alert",
            Subject: "System alert: {{ service }}",
            Html: WalletShell(
                NoticeHeader("Operations", "#B42318", "System alert: {{ service }}"),
                "{% for issue in issues %}",
                WalletParagraph(
                    "{% if issue.problem == 'outbox_stale' %}Messages from {{ issue.service }} are waiting to be sent longer than expected.{% elsif issue.problem == 'dead_letters' %}Messages in {{ issue.service }} failed and are parked in the dead-letter queue.{% else %}A background job of {{ issue.service }} failed several times in a row.{% endif %}"
                ),
                WalletDetails(
                    WalletRow("Service", "{{ issue.service }}"),
                    "{% if issue.job %}" + WalletRow("Job", "{{ issue.job }}") + "{% endif %}",
                    WalletRow(
                        "{% if issue.problem == 'job_failing' %}Failures in a row{% else %}Messages{% endif %}",
                        "{{ issue.count }}"
                    ),
                    "{% if issue.age_minutes %}" + WalletRow("Oldest", "{{ issue.age_minutes }} min") + "{% endif %}",
                    WalletRow("Detected", "{{ detected_at }}")
                ),
                "{% endfor %}",
                WalletParagraph(
                    "Review it in System health in the console. Replaying or discarding a message needs a reason and a recent sign-in."
                ),
                "{% if console_url %}" + WalletButton("{{ console_url }}", "Open the console") + "{% endif %}",
                WalletNote(
                    "You're receiving this because you're a platform operator on {{ product_name }}. You get one email with everything that's pending once a day, and another one only if something new fails."
                )
            ),
            Variables:
            [
                ("service", VariableType.String, true, null, "Primer servicio afectado y cuántos más (billing +2)."),
                (
                    "issues",
                    VariableType.String,
                    true,
                    null,
                    "Lista de objetos { service, problem, job, count, age_minutes }; problem: outbox_stale, dead_letters o job_failing."
                ),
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
