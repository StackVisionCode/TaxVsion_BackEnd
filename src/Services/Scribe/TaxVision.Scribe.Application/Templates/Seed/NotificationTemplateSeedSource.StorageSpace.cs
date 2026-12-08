using TaxVision.Scribe.Domain.Templates;

namespace TaxVision.Scribe.Application.Templates.Seed;

/// <summary>
/// Avisos de espacio a quien administra el almacenamiento de la oficina: casi lleno, lleno, archivos que esperan
/// espacio y grabaciones que se borrarán. Los manda la plataforma sobre <c>system-base</c>; el único enlace es
/// <c>/storage</c>. Los clientes nunca los reciben.
/// </summary>
public static partial class NotificationTemplateSeedSource
{
    /// <summary>v55 (por plantilla): las 4 plantillas de espacio de almacenamiento.</summary>
    private const int StorageSpaceVersion = 55;

    private static NotificationTemplateSeed StorageAlmostFull { get; } =
        StorageSpaceNotice(
            "storage.almost_full",
            "Storage — Almost full",
            "Your office's storage is almost full",
            "#D97706",
            "Your storage is almost full",
            [
                WalletParagraph(
                    "Only <strong style=\"color:#23384B;\">{{ available_label }}</strong> left. Free up space or get more storage so new files keep saving."
                ),
                StorageSpaceDetails(),
            ],
            StorageSpaceUsageVariables()
        );

    private static NotificationTemplateSeed StorageFull { get; } =
        StorageSpaceNotice(
            "storage.full",
            "Storage — Full",
            "Your office's storage is full",
            "#B42318",
            "Your storage is full",
            [
                WalletParagraph("New uploads can't be saved, including the ones your clients send."),
                WalletParagraph(
                    "Signed documents, invoices and recordings aren't lost: they wait and are saved on their own when there's space."
                ),
                StorageSpaceDetails(),
            ],
            StorageSpaceUsageVariables()
        );

    private static NotificationTemplateSeed StorageFilesWaiting { get; } =
        StorageSpaceNotice(
            "storage.files_waiting",
            "Storage — Files waiting for space",
            "Some of your office's files are waiting for storage space",
            "#D97706",
            "Files are waiting for space",
            [
                WalletParagraph(
                    "These files didn't fit in your storage. They're safe and will be saved on their own when there's space."
                ),
                WalletDetails(
                    "{% if signature_count %}"
                        + WalletRow("Signature files", "{{ signature_count }}")
                        + "{% endif %}{% if document_count %}"
                        + WalletRow("Documents", "{{ document_count }}")
                        + "{% endif %}{% if recording_count %}"
                        + WalletRow("Recording files", "{{ recording_count }}")
                        + "{% endif %}",
                    WalletRow("Waiting since", "{{ waiting_since }}"),
                    WalletRow("Space needed", "{{ missing_label }}"),
                    WalletRow("Available", "{{ available_label }} / {{ max_label }}")
                ),
            ],
            [
                (
                    "signature_count",
                    VariableType.Number,
                    false,
                    null,
                    "Archivos de firma que esperan; ausente si no hay."
                ),
                ("document_count", VariableType.Number, false, null, "Documentos que esperan; ausente si no hay."),
                (
                    "recording_count",
                    VariableType.Number,
                    false,
                    null,
                    "Archivos de grabación que esperan; ausente si no hay."
                ),
                ("waiting_since", VariableType.Date, true, null, "Instante tipado desde el que espera el más antiguo."),
                ("missing_label", VariableType.String, true, null, "Espacio que falta, ya con su unidad."),
                ("available_label", VariableType.String, true, null, "Espacio libre, ya con su unidad."),
                ("max_label", VariableType.String, true, null, "Espacio contratado, ya con su unidad."),
            ]
        );

    private static NotificationTemplateSeed StorageRecordingsExpiring { get; } =
        StorageSpaceNotice(
            "storage.recordings_expiring",
            "Storage — Recordings will be deleted",
            "Recordings waiting for storage space will be deleted soon",
            "#B42318",
            "Recordings will be deleted soon",
            [
                WalletParagraph(
                    "Your office has recording files that didn't fit in your storage. They'll be deleted from <strong style=\"color:#23384B;\">{{ deletes_at }}</strong> and can't be recovered after that."
                ),
                WalletParagraph("Free up space or get more storage before then to keep them."),
                WalletDetails(WalletRow("Recording files", "{{ file_count }}")),
            ],
            [
                ("file_count", VariableType.Number, true, null, "Archivos de grabación que se borrarán."),
                ("deletes_at", VariableType.Date, true, null, "Instante tipado a partir del que se borra el primero."),
            ]
        );

    private static string StorageSpaceDetails() =>
        WalletDetails(
            WalletRow("Your plan", "{{ max_label }}"),
            WalletRow("Used", "{{ used_label }}"),
            WalletRow("Reserved", "{{ reserved_label }}"),
            WalletRow("Available", "{{ available_label }}")
        );

    private static List<(string, VariableType, bool, string?, string?)> StorageSpaceUsageVariables() =>
        [
            ("max_label", VariableType.String, true, null, "Espacio contratado, ya con su unidad."),
            ("used_label", VariableType.String, true, null, "Espacio usado, ya con su unidad."),
            ("reserved_label", VariableType.String, true, null, "Espacio apartado por subidas en curso."),
            ("available_label", VariableType.String, true, null, "Espacio libre, ya con su unidad."),
        ];

    private static NotificationTemplateSeed StorageSpaceNotice(
        string templateKey,
        string name,
        string subject,
        string accent,
        string title,
        string[] rows,
        List<(string, VariableType, bool, string?, string?)> variables
    ) =>
        new(
            EventKey: templateKey + ".v1",
            TemplateKey: templateKey,
            Name: name,
            Subject: subject,
            Html: WalletShell([
                NoticeHeader("Storage", accent, title),
                .. rows,
                WalletButton("{{ storage_url }}", "Open Storage"),
                WalletNote(ExternalDriveAudienceNote),
            ]),
            Variables:
            [
                .. variables,
                ("storage_url", VariableType.Url, true, null, "Storage en el CRM de la oficina."),
                NoticeProductName,
            ],
            ContentVersion: StorageSpaceVersion
        );
}
