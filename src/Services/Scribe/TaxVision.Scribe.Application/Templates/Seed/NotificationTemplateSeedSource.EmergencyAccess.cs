using TaxVision.Scribe.Domain.Templates;

namespace TaxVision.Scribe.Application.Templates.Seed;

/// <summary>
/// DV2-05: aviso a los administradores de una oficina cuando empieza o termina la concesión de emergencia del equipo de
/// seguridad. No lleva el detalle del incidente ni quién la pidió. Plantilla de sistema; nadie la sustituye.
/// </summary>
public static partial class NotificationTemplateSeedSource
{
    /// <summary>v49 (por plantilla): plantilla nueva del aviso de acceso de emergencia a la oficina.</summary>
    private const int EmergencyAccessNoticeVersion = 49;

    private static NotificationTemplateSeed EmergencyAccessOfficeNotice { get; } =
        new(
            EventKey: "auth.emergency_access_office_notice.v1",
            TemplateKey: "auth.emergency_access_office_notice",
            Name: "Platform — Emergency access notice to an office",
            Subject: "{% if change == 'started' %}Emergency access to your office started{% else %}Emergency access to your office ended{% endif %}",
            Html: WalletShell(
                NoticeHeader(
                    "Security",
                    "#B42318",
                    "{% if change == 'started' %}Emergency access to your office started{% else %}Emergency access to your office ended{% endif %}"
                ),
                WalletParagraph(
                    "{% if change == 'started' %}The {{ product_name }} security team has temporary, audited access to your office to contain a security incident.{% else %}The temporary emergency access of the {{ product_name }} security team to your office ended.{% endif %}"
                ),
                WalletDetails(
                    WalletRow(
                        "{% if change == 'started' %}Ends no later than{% else %}Ended{% endif %}",
                        "{% if change == 'started' %}{{ expires_at }}{% else %}{{ ended_at }}{% endif %}"
                    )
                ),
                WalletParagraph(
                    "{% if change == 'started' %}No action is needed. The access ends on its own, and every action is recorded.{% else %}No action is needed.{% endif %}"
                ),
                WalletNote(
                    "You're receiving this because you're an administrator of your office on {{ product_name }}."
                )
            ),
            Variables:
            [
                ("change", VariableType.String, true, null, "Código del cambio: started o ended."),
                (
                    "expires_at",
                    VariableType.Date,
                    false,
                    null,
                    "Instante tipado en que vence la concesión (solo al empezar)."
                ),
                (
                    "ended_at",
                    VariableType.Date,
                    false,
                    null,
                    "Instante tipado en que terminó la concesión (solo al terminar)."
                ),
                NoticeProductName,
            ],
            ContentVersion: EmergencyAccessNoticeVersion
        );
}
