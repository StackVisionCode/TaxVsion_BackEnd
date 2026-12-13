using TaxVision.Scribe.Domain.Templates;

namespace TaxVision.Scribe.Application.Templates.Seed;

/// <summary>
/// CP-09 (D-91): la oficina se cerró. A cada cliente de su portal: hasta qué fecha puede entrar solo a descargar sus
/// documentos y recibos, y que después ya no puede entrar. La fecha llega tipada.
/// </summary>
public static partial class NotificationTemplateSeedSource
{
    /// <summary>v62: plantilla nueva.</summary>
    private const int ClosedOfficePortalNoticeVersion = 62;

    private static NotificationTemplateSeed ClosedOfficePortalNotice { get; } =
        new(
            EventKey: "auth.closed_office_portal_notice.v1",
            TemplateKey: "auth.closed_office_portal_notice",
            Name: "Portal — Closed office download notice",
            Subject: "{{ office_name }} closed: download your documents by {{ access_until_date }}",
            Html: WalletShell(
                NoticeHeader("Account", "#B42318", "Your tax office closed"),
                WalletParagraph("Hi{% if first_name %} {{ first_name }}{% endif %},"),
                WalletParagraph(
                    "{{ office_name }} closed its office on {{ product_name }}. Until {{ access_until_date }}, you can sign in to the client portal only to download your documents and receipts. Chat, payments and the rest of the portal are no longer available."
                ),
                WalletDetails(WalletRow("Download available until", "{{ access_until_date }}")),
                WalletButton("{{ login_url }}", "Download your documents"),
                WalletParagraph("After that date, you can no longer sign in to this portal."),
                WalletNote("You're receiving this because you have a client portal account with {{ office_name }}.")
            ),
            Variables:
            [
                ("first_name", VariableType.String, false, null, "Nombre del cliente; vacío = saludo sin nombre."),
                ("office_name", VariableType.String, true, null, "Nombre de la oficina cerrada."),
                ("access_until_date", VariableType.Date, true, null, "Fecha tipada del fin del plazo de descarga."),
                ("login_url", VariableType.Url, true, null, "Entrada del portal de la oficina (/client/auth/login)."),
                NoticeProductName,
            ],
            ContentVersion: ClosedOfficePortalNoticeVersion
        );
}
