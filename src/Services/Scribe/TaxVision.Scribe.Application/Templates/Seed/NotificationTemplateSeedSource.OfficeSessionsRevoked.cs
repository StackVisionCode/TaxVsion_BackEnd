using TaxVision.Scribe.Domain.Templates;

namespace TaxVision.Scribe.Application.Templates.Seed;

/// <summary>
/// V2-F3-L03: aviso a los administradores de una oficina cuando el equipo de seguridad cortó todas sus sesiones para
/// contener un incidente. No lleva el detalle del incidente ni quién lo hizo. Plantilla de sistema; nadie la sustituye.
/// </summary>
public static partial class NotificationTemplateSeedSource
{
    /// <summary>v50 (por plantilla): plantilla nueva del aviso de sesiones cortadas en la oficina.</summary>
    private const int OfficeSessionsRevokedNoticeVersion = 50;

    private static NotificationTemplateSeed OfficeSessionsRevokedNotice { get; } =
        new(
            EventKey: "auth.office_sessions_revoked_notice.v1",
            TemplateKey: "auth.office_sessions_revoked_notice",
            Name: "Platform — Office sessions signed out by security",
            Subject: "Everyone in your office was signed out",
            Html: WalletShell(
                NoticeHeader("Security", "#B42318", "Everyone in your office was signed out"),
                WalletParagraph(
                    "To contain a security incident, the {{ product_name }} security team signed out every session of your office."
                ),
                WalletDetails(
                    WalletRow("Sessions signed out", "{{ revoked_count }}"),
                    WalletRow("When", "{{ revoked_at }}")
                ),
                WalletParagraph(
                    "Everyone can sign in again. If you notice anything unusual, change your password and review your team's access."
                ),
                WalletNote(
                    "You're receiving this because you're an administrator of your office on {{ product_name }}."
                )
            ),
            Variables:
            [
                ("revoked_count", VariableType.Number, true, null, "Cuántas sesiones se cortaron."),
                ("revoked_at", VariableType.Date, true, null, "Instante tipado del corte."),
                NoticeProductName,
            ],
            ContentVersion: OfficeSessionsRevokedNoticeVersion
        );
}
