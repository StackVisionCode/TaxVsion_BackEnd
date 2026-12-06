using TaxVision.Scribe.Domain.Templates;

namespace TaxVision.Scribe.Application.Templates.Seed;

/// <summary>
/// V2-F5-L09: aviso al dueño de una oficina cerrada antes de purgar sus datos (30 días antes y el día de la purga).
/// Plantilla de sistema; nadie la sustituye.
/// </summary>
public static partial class NotificationTemplateSeedSource
{
    /// <summary>v51 (por plantilla): plantilla nueva del aviso de purga de una oficina cerrada.</summary>
    private const int TenantPurgeNoticeVersion = 51;

    private static NotificationTemplateSeed TenantPurgeNotice { get; } =
        new(
            EventKey: "tenant.purge_notice_due.v1",
            TemplateKey: "tenant.purge_notice_due",
            Name: "Platform — Closed office data deletion notice",
            Subject: "{% if is_purge_day %}Your closed office's data is deleted today{% else %}Your closed office's data will be deleted on {{ purge_date }}{% endif %}",
            Html: WalletShell(
                NoticeHeader("Account", "#B42318", "Your closed office's data will be deleted"),
                WalletParagraph(
                    "Your office on {{ product_name }} was closed. As scheduled, all of its data will be permanently deleted."
                ),
                WalletDetails(
                    WalletRow("Closed on", "{{ closed_date }}"),
                    WalletRow("Deletion date", "{{ purge_date }}")
                ),
                WalletParagraph(
                    "If your office must keep its records longer because of a legal obligation, contact support before that date."
                ),
                WalletNote("You're receiving this because you're the owner of this office on {{ product_name }}.")
            ),
            Variables:
            [
                ("is_purge_day", VariableType.Bool, true, "false", "Si hoy es el día de la purga."),
                ("purge_date", VariableType.Date, true, null, "Fecha tipada de la purga."),
                ("closed_date", VariableType.Date, true, null, "Fecha tipada del cierre."),
                NoticeProductName,
            ],
            ContentVersion: TenantPurgeNoticeVersion
        );
}
