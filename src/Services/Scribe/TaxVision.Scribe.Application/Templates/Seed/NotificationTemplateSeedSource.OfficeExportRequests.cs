using TaxVision.Scribe.Domain.Templates;

namespace TaxVision.Scribe.Application.Templates.Seed;

/// <summary>
/// Pedido de exportación de una oficina bloqueada o cerrada: aviso a los operadores que pueden liberarla (nuevo o sin
/// respuesta) y respuesta a quien lo pidió. Plantillas de sistema; las fechas llegan tipadas.
/// </summary>
public static partial class NotificationTemplateSeedSource
{
    /// <summary>v70 (por plantilla): plantillas nuevas.</summary>
    private const int OfficeExportRequestsVersion = 70;

    private static NotificationTemplateSeed OfficeExportRequested { get; } =
        new(
            EventKey: "platform.office_export_requested.v1",
            TemplateKey: "platform.office_export_requested",
            Name: "Platform — Office data export requested",
            Subject: "{% if is_reminder %}Still waiting: data export request from {{ office_name }} ({{ ticket_number }}){% else %}Data export request from {{ office_name }} ({{ ticket_number }}){% endif %}",
            Html: WalletShell(
                NoticeHeader("Offices", "#B54708", "Data export request"),
                WalletParagraph(
                    "{% if is_reminder %}This request is still waiting for an answer. The office can't download its data until you reply, and its closing date is on hold.{% else %}An administrator asked for a copy of the office's data. The office can't download anything until you release it.{% endif %}"
                ),
                WalletDetails(
                    WalletRow("Request", "{{ ticket_number }}"),
                    WalletRow("Office", "{{ office_name }}"),
                    WalletRow("Office status", "{% if is_closed %}Closed{% else %}Blocked for billing{% endif %}"),
                    WalletRow("Requested by", "{{ requested_by }}"),
                    WalletRow("Requested", "{{ requested_at }}")
                ),
                WalletParagraph(
                    "Confirm who is asking before you release it. An unpaid balance is not a reason to decline."
                ),
                "{% if console_url %}" + WalletButton("{{ console_url }}", "Review the request") + "{% endif %}",
                WalletNote("You're receiving this because you're a platform operator on {{ product_name }}.")
            ),
            Variables:
            [
                ("office_name", VariableType.String, true, null, "Nombre de la oficina."),
                ("ticket_number", VariableType.String, true, null, "Número visible del pedido (EX-1042)."),
                ("is_closed", VariableType.Bool, true, "false", "Oficina cerrada; si no, bloqueada por pago."),
                ("requested_by", VariableType.String, true, null, "Nombre del administrador que lo pidió."),
                ("requested_at", VariableType.Date, true, null, "Instante tipado del pedido."),
                ("is_reminder", VariableType.Bool, true, "false", "Recordatorio de un pedido sin respuesta."),
                (
                    "console_url",
                    VariableType.Url,
                    false,
                    null,
                    "La oficina en la consola de plataforma; sin ella el correo sale sin botón."
                ),
                NoticeProductName,
            ],
            ContentVersion: OfficeExportRequestsVersion
        );

    private static NotificationTemplateSeed OfficeExportDecided { get; } =
        new(
            EventKey: "auth.office_export_decided.v1",
            TemplateKey: "auth.office_export_decided",
            Name: "Office — Data export request answered",
            Subject: "{% if released %}Your data is ready to download{% else %}We couldn't release your data{% endif %} ({{ ticket_number }})",
            Html: WalletShell(
                NoticeHeader("Account", "#1E466B", "Your data export request"),
                WalletParagraph("Hi{% if first_name %} {{ first_name }}{% endif %},"),
                WalletParagraph(
                    "{% if released %}We approved your request for a copy of the data of {{ office_name }}. Sign in to download it until {{ available_until }}.{% else %}We reviewed your request for a copy of the data of {{ office_name }} and couldn't release it.{% endif %}"
                ),
                "{% unless released %}"
                    + WalletParagraph(
                        "{% if decline_reason == 'IdentityNotConfirmed' %}Reason: we couldn't confirm the identity of the person who asked.{% elsif decline_reason == 'SuspectedFraud' %}Reason: we found signs of possible fraud on this request.{% else %}Reason: a legal order prevents us from releasing this data.{% endif %}"
                    )
                    + WalletParagraph("You can send a new request from the same screen, or contact support.")
                    + "{% endunless %}",
                WalletDetails(
                    WalletRow("Request", "{{ ticket_number }}"),
                    "{% if available_until %}" + WalletRow("Available until", "{{ available_until }}") + "{% endif %}"
                ),
                WalletButton("{{ office_url }}", "Open your office"),
                WalletNote("You're receiving this because you asked for a copy of your office's data.")
            ),
            Variables:
            [
                ("first_name", VariableType.String, false, null, "Nombre de quien lo pidió; vacío = sin nombre."),
                ("office_name", VariableType.String, true, null, "Nombre de la oficina."),
                ("ticket_number", VariableType.String, true, null, "Número visible del pedido (EX-1042)."),
                ("released", VariableType.Bool, true, "false", "Si se liberaron las descargas."),
                ("available_until", VariableType.Date, false, null, "Instante tipado del fin de la liberación."),
                (
                    "decline_reason",
                    VariableType.String,
                    false,
                    null,
                    "IdentityNotConfirmed, SuspectedFraud o LegalOrder cuando no se liberó."
                ),
                ("office_url", VariableType.Url, true, null, "El CRM de la oficina (su subdominio)."),
                NoticeProductName,
            ],
            ContentVersion: OfficeExportRequestsVersion
        );
}
