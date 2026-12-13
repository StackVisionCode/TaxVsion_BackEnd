using TaxVision.Scribe.Domain.Templates;

namespace TaxVision.Scribe.Application.Templates.Seed;

/// <summary>
/// SP-37: aviso a los operadores con <c>platform.security.events.read</c> cuando Auth registra una alerta de seguridad
/// (inicios fallidos, accesos denegados, rol de administrador o dueño, acción de soporte). Solo metadatos; la IP va
/// enmascarada. Plantilla de sistema.
/// </summary>
public static partial class NotificationTemplateSeedSource
{
    /// <summary>v64 (por plantilla): plantilla nueva.</summary>
    private const int PlatformSecurityAlertVersion = 64;

    private const string SecurityAlertTitle =
        "{% if kind == 'failed_logins_by_account' %}Repeated failed sign-ins on one account"
        + "{% elsif kind == 'failed_logins_by_ip' %}Repeated failed sign-ins from one IP"
        + "{% elsif kind == 'access_denied_by_user' %}Repeated denied access by one user"
        + "{% elsif kind == 'privileged_role_granted' %}Administrator role granted"
        + "{% elsif kind == 'owner_changed' %}Owner changed"
        + "{% elsif kind == 'support_action_requested' %}Support action requested"
        + "{% elsif kind == 'support_action_applied' %}Support action applied"
        + "{% else %}Security alert{% endif %}";

    // Corto: con el español, el asunto no puede pasar de 500 caracteres.
    private const string SecurityAlertSubject =
        "{% if kind contains 'failed' %}failed sign-ins{% elsif kind contains 'denied' %}denied access"
        + "{% elsif kind contains 'support' %}support action{% else %}role or owner change{% endif %}";

    private static NotificationTemplateSeed PlatformSecurityAlert { get; } =
        new(
            EventKey: "platform.security_alert.v1",
            TemplateKey: "platform.security_alert",
            Name: "Platform — Security alert",
            Subject: "Security alert: " + SecurityAlertSubject,
            Html: WalletShell(
                NoticeHeader("Security", "#B42318", SecurityAlertTitle),
                WalletParagraph(
                    "{% if window_minutes > 0 %}It happened {{ count }} times in the last {{ window_minutes }} minutes.{% else %}Check that this change was expected.{% endif %}"
                ),
                WalletDetails(
                    "{% if office_id %}" + WalletRow("Office", "{{ office_id }}") + "{% endif %}",
                    "{% if user_id %}" + WalletRow("Account", "{{ user_id }}") + "{% endif %}",
                    "{% if ip_address %}" + WalletRow("IP", "{{ ip_address }}") + "{% endif %}",
                    "{% if detail %}" + WalletRow("Detail", "{{ detail }}") + "{% endif %}",
                    WalletRow("Detected", "{{ detected_at }}")
                ),
                WalletParagraph(
                    "Review it in Security alerts in the console. The thresholds are set in the same page."
                ),
                "{% if console_url %}" + WalletButton("{{ console_url }}", "Open the console") + "{% endif %}",
                WalletNote("You're receiving this because you're a platform operator on {{ product_name }}.")
            ),
            Variables:
            [
                (
                    "kind",
                    VariableType.String,
                    true,
                    null,
                    "Tipo de alerta de Auth (failed_logins_by_ip, owner_changed…)."
                ),
                (
                    "count",
                    VariableType.Number,
                    true,
                    null,
                    "Veces que pasó en la ventana (1 en las alertas por hecho)."
                ),
                ("window_minutes", VariableType.Number, true, null, "Ventana en minutos; 0 en las alertas por hecho."),
                ("office_id", VariableType.String, false, null, "Id de la oficina afectada, si la hay."),
                ("user_id", VariableType.String, false, null, "Id de la cuenta afectada, si la hay."),
                ("ip_address", VariableType.String, false, null, "IP enmascarada (solo inicios fallidos por IP)."),
                ("detail", VariableType.String, false, null, "Rol concedido o tipo de acción de soporte."),
                ("detected_at", VariableType.Date, true, null, "Instante tipado de la detección."),
                (
                    "console_url",
                    VariableType.Url,
                    false,
                    null,
                    "Las alertas de seguridad en la consola; sin ella el correo sale sin botón."
                ),
                NoticeProductName,
            ],
            ContentVersion: PlatformSecurityAlertVersion
        );
}
