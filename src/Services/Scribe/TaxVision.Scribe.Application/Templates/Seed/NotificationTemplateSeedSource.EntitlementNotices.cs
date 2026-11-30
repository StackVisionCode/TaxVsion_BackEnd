using TaxVision.Scribe.Domain.Templates;

namespace TaxVision.Scribe.Application.Templates.Seed;

/// <summary>
/// Avisos de derechos y cuotas a los administradores de la oficina (Inv. 04): External Drive suspendido, a 7 días de
/// revocarse y revocado (F4), y una firma automática que no salió por falta de cuota (F5). Los manda la plataforma con
/// su marca, sobre <c>system-base</c>; la oficina no los puede sustituir. Sin enlaces de acceso a la cuenta ni datos
/// de la nube externa: el único enlace es <c>/storage</c> o la solicitud. Las fechas llegan tipadas.
/// </summary>
public static partial class NotificationTemplateSeedSource
{
    /// <summary>v46 (por plantilla): las 4 plantillas nuevas de avisos de derechos y cuotas.</summary>
    private const int EntitlementNoticesVersion = 46;

    private const string ExternalDriveAudienceNote =
        "You're receiving this because you manage storage for your office on {{ product_name }}.";

    private const string SignatureAudienceNote =
        "You're receiving this because you manage signature requests for your office on {{ product_name }}.";

    private static NotificationTemplateSeed ExternalDriveSuspended { get; } =
        ExternalDriveNotice(
            "storage.external_drive_suspended",
            "Storage — External Drive paused",
            "Your office's {{ provider_name }} connection is paused",
            "#D97706",
            "Your {{ provider_name }} connection is paused",
            [
                "External Drive isn't included in your office's plan right now, so copies to {{ provider_name }} are paused.",
                "If it's restored by <strong style=\"color:#23384B;\">{{ grace_ends_at }}</strong>, the connection comes back on its own. After that date it's removed. Nothing in {{ provider_name }} is deleted.",
            ],
            withGrace: true
        );

    private static NotificationTemplateSeed ExternalDriveGraceEnding { get; } =
        ExternalDriveNotice(
            "storage.external_drive_grace_ending",
            "Storage — External Drive ends in 7 days",
            "Your office's {{ provider_name }} connection ends in 7 days",
            "#D97706",
            "Your {{ provider_name }} connection ends in 7 days",
            [
                "On <strong style=\"color:#23384B;\">{{ grace_ends_at }}</strong> your office's {{ provider_name }} connection will be removed because External Drive isn't included in your plan.",
                "Restore it before then to keep the connection. Nothing in {{ provider_name }} is deleted.",
            ],
            withGrace: true
        );

    private static NotificationTemplateSeed ExternalDriveRevoked { get; } =
        ExternalDriveNotice(
            "storage.external_drive_revoked",
            "Storage — External Drive removed",
            "Your office's {{ provider_name }} connection was removed",
            "#B42318",
            "Your {{ provider_name }} connection was removed",
            [
                "External Drive wasn't restored in time, so your office's {{ provider_name }} connection was removed.",
                "Files already copied to {{ provider_name }} stay there. To use it again, connect it from Storage.",
            ],
            withGrace: false
        );

    private static NotificationTemplateSeed SignatureAutoSendBlockedByQuota { get; } =
        new(
            EventKey: "sig.auto_send_blocked_by_quota.v1",
            TemplateKey: "sig.auto_send_blocked_by_quota",
            Name: "Signature — Automatic send blocked by quota",
            Subject: "A signature request wasn't sent: no requests left this period",
            Html: WalletShell(
                NoticeHeader("Signature", "#D97706", "A signature request wasn't sent"),
                WalletParagraph(
                    "<strong style=\"color:#23384B;\">{{ request_title }}</strong> was created from a form, but it wasn't sent automatically because your office has no signature requests left this period."
                ),
                WalletParagraph(
                    "It's saved as a draft. Your requests reset on <strong style=\"color:#23384B;\">{{ resets_at }}</strong>; you can send it then."
                ),
                WalletButton("{{ request_url }}", "Open the request"),
                WalletNote(SignatureAudienceNote)
            ),
            Variables:
            [
                ("request_title", VariableType.String, true, null, "Nombre de la solicitud de firma."),
                (
                    "resets_at",
                    VariableType.Date,
                    true,
                    null,
                    "Instante tipado del reinicio del período: Scribe imprime la fecha en la zona de quien lee."
                ),
                ("request_url", VariableType.Url, true, null, "La solicitud en el CRM de la oficina."),
                NoticeProductName,
            ],
            ContentVersion: EntitlementNoticesVersion
        );

    private static NotificationTemplateSeed ExternalDriveNotice(
        string templateKey,
        string name,
        string subject,
        string accent,
        string title,
        string[] paragraphs,
        bool withGrace
    )
    {
        var rows = new List<string> { NoticeHeader("Storage", accent, title) };
        foreach (var paragraph in paragraphs)
            rows.Add(WalletParagraph(paragraph));
        rows.Add(WalletButton("{{ storage_url }}", "Open Storage"));
        rows.Add(WalletNote(ExternalDriveAudienceNote));

        List<(string, VariableType, bool, string?, string?)> variables =
        [
            ("provider_name", VariableType.String, true, null, "Google Drive, OneDrive o Dropbox."),
            ("storage_url", VariableType.Url, true, null, "Storage en el CRM de la oficina."),
            NoticeProductName,
        ];
        if (withGrace)
            variables.Insert(
                1,
                (
                    "grace_ends_at",
                    VariableType.Date,
                    true,
                    null,
                    "Instante tipado del fin de la gracia: Scribe imprime la fecha en la zona de quien lee."
                )
            );

        return new(
            EventKey: templateKey + ".v1",
            TemplateKey: templateKey,
            Name: name,
            Subject: subject,
            Html: WalletShell([.. rows]),
            Variables: variables,
            ContentVersion: EntitlementNoticesVersion
        );
    }

    // Literal y no WalletProductName: el orden de inicio de los estáticos entre archivos parciales no está fijo.
    private static (string, VariableType, bool, string?, string?) NoticeProductName =>
        (
            "product_name",
            VariableType.String,
            false,
            "TaxOffix",
            "Branding del producto (lo inyecta el renderer desde PlatformSettings)."
        );

    private static string NoticeHeader(string eyebrow, string accent, string title) =>
        $"""<tr><td style="padding-bottom:2px;font-family:Arial,Helvetica,sans-serif;font-size:11px;line-height:16px;letter-spacing:1.2px;text-transform:uppercase;color:#70869A;mso-line-height-rule:exactly;">{eyebrow}</td></tr>"""
        + $"""<tr><td style="padding:6px 0 16px 0;"><table role="presentation" width="40" cellpadding="0" cellspacing="0" border="0"><tr><td height="3" bgcolor="{accent}" style="background-color:{accent};height:3px;line-height:3px;font-size:0;">&nbsp;</td></tr></table></td></tr>"""
        + $"""<tr><td style="padding-bottom:12px;font-family:Arial,Helvetica,sans-serif;font-size:26px;line-height:34px;font-weight:bold;color:#23384B;mso-line-height-rule:exactly;">{title}</td></tr>""";
}
