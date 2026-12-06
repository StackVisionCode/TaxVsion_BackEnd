using TaxVision.Scribe.Domain.Templates;

namespace TaxVision.Scribe.Application.Templates.Seed;

/// <summary>
/// V2-F8-L10: aviso al TenantAdmin cuando un operador registra un aviso DMCA contra un archivo de la oficina. Nombra el
/// archivo por su id y su categoría, nunca por su nombre, y explica cómo contranotificar. Plantilla de sistema.
/// </summary>
public static partial class NotificationTemplateSeedSource
{
    /// <summary>v53 (por plantilla): plantilla nueva del aviso DMCA a la oficina del archivo.</summary>
    private const int DmcaNoticeRecordedVersion = 53;

    private static NotificationTemplateSeed DmcaNoticeRecorded { get; } =
        new(
            EventKey: "cloudstorage.dmca_notice_recorded.v1",
            TemplateKey: "cloudstorage.dmca_notice_recorded",
            Name: "Storage — File removed after a DMCA notice",
            Subject: "A file in your office was removed after a DMCA notice",
            Html: WalletShell(
                NoticeHeader("Legal", "#DC2626", "A file in your office was removed"),
                WalletParagraph(
                    "After a copyright (DMCA) notice, a file in your office was removed. No one can open, download or share it."
                ),
                WalletDetails(
                    WalletRow("Date", "{{ recorded_at }}"),
                    WalletRow("File reference", "{{ file_reference }}"),
                    WalletRow(
                        "File type",
                        "{% if category == 'Documents' %}Document{% elsif category == 'Images' %}Image{% elsif category == 'Video & Audio' %}Video or audio{% else %}Other{% endif %}"
                    ),
                    WalletRow("Notice reference", "{{ notice_reference }}")
                ),
                WalletParagraph("<strong style=\"color:#23384B;\">How to submit a counter-notice</strong>"),
                WalletParagraph(
                    "If you believe the file was removed by mistake or misidentified, contact {{ product_name }} support with the notice reference, your name, address and phone number, and a statement under penalty of perjury that you believe in good faith the file was removed by mistake."
                ),
                WalletNote(
                    "You're receiving this because you're an administrator of your office on {{ product_name }}."
                )
            ),
            Variables:
            [
                ("recorded_at", VariableType.Date, true, null, "Instante tipado del registro del aviso."),
                ("notice_reference", VariableType.String, true, null, "Id del aviso DMCA (NoticeId)."),
                ("file_reference", VariableType.String, true, null, "Id del archivo retirado; nunca su nombre."),
                (
                    "category",
                    VariableType.String,
                    true,
                    null,
                    "Categoría del archivo: Documents, Images, Video & Audio u Others."
                ),
                NoticeProductName,
            ],
            ContentVersion: DmcaNoticeRecordedVersion
        );
}
