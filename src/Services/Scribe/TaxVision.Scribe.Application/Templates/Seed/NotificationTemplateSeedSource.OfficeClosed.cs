using TaxVision.Scribe.Domain.Templates;

namespace TaxVision.Scribe.Application.Templates.Seed;

/// <summary>
/// CP-08 (D-45): la oficina se cerró. Al dueño y a los administradores: hasta qué fecha pueden entrar y exportar sus
/// datos desde la pantalla de la oficina cerrada, y que después se borran salvo lo que la ley obliga a conservar.
/// Plantilla de sistema; la fecha llega tipada.
/// </summary>
public static partial class NotificationTemplateSeedSource
{
    /// <summary>v70: los datos se piden y TaxOffix los libera.</summary>
    private const int OfficeClosedNoticeVersion = 70;

    private static NotificationTemplateSeed OfficeClosedNotice { get; } =
        new(
            EventKey: "tenant.office_closed.v1",
            TemplateKey: "tenant.office_closed",
            Name: "Platform — Office closed notice",
            Subject: "Your office on {{ product_name }} was closed",
            Html: WalletShell(
                NoticeHeader("Account", "#B42318", "Your office was closed"),
                WalletParagraph(
                    "Your office on {{ product_name }} was closed. Until {{ export_until_date }}, an administrator can sign in and request a copy of the office's data with Request data export, on the screen that says the office is closed. We review the request and then the downloads open."
                ),
                WalletDetails(WalletRow("Request it before", "{{ export_until_date }}")),
                "{% if export_url %}" + WalletButton("{{ export_url }}", "Request your data") + "{% endif %}",
                WalletParagraph(
                    "After that date, the office's data is permanently deleted as scheduled, except the records we must keep by law."
                ),
                WalletNote("You're receiving this because you manage this office on {{ product_name }}.")
            ),
            Variables:
            [
                (
                    "export_until_date",
                    VariableType.Date,
                    true,
                    null,
                    "Fecha tipada del fin de la ventana de exportación."
                ),
                (
                    "export_url",
                    VariableType.Url,
                    false,
                    null,
                    "Pantalla de exportación de la oficina cerrada en el CRM (/blocked/closed-office). Vacío = sin botón."
                ),
                NoticeProductName,
            ],
            ContentVersion: OfficeClosedNoticeVersion
        );
}
