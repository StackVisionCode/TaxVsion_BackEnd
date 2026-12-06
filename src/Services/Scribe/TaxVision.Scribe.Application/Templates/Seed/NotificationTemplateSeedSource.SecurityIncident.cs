using TaxVision.Scribe.Domain.Templates;

namespace TaxVision.Scribe.Application.Templates.Seed;

/// <summary>
/// DV2-22: aviso a los administradores de una oficina afectada por un incidente de seguridad. Solo lleva los datos de
/// esa oficina (fecha de descubrimiento, gravedad, personas afectadas y si los datos estaban cifrados), sin nombres ni
/// datos de otras oficinas. Plantilla de sistema; nadie la sustituye.
/// </summary>
public static partial class NotificationTemplateSeedSource
{
    /// <summary>v48 (por plantilla): plantilla nueva del aviso de incidente a la oficina.</summary>
    private const int SecurityIncidentNoticeVersion = 48;

    private static NotificationTemplateSeed SecurityIncidentOfficeNotice { get; } =
        new(
            EventKey: "auth.security_incident_office_notice.v1",
            TemplateKey: "auth.security_incident_office_notice",
            Name: "Platform — Security incident notice to an office",
            Subject: "Security incident affecting your office",
            Html: WalletShell(
                NoticeHeader("Security", "#B42318", "Security incident affecting your office"),
                WalletParagraph(
                    "{{ product_name }} identified a security incident that affected information your office keeps on the platform."
                ),
                WalletDetails(
                    WalletRow("Discovered", "{{ discovered_at }}"),
                    WalletRow(
                        "Severity",
                        "{% if severity == 'Critical' %}Critical{% elsif severity == 'High' %}High{% elsif severity == 'Medium' %}Medium{% else %}Low{% endif %}"
                    ),
                    WalletRow("People affected in your office", "{{ affected_count }}"),
                    WalletRow(
                        "Data protection",
                        "{% if data_encryption == 'Encrypted' %}Encrypted{% elsif data_encryption == 'KeyCompromised' %}Encrypted, key exposed{% else %}Not encrypted{% endif %}"
                    )
                ),
                WalletParagraph(
                    "Our security team will contact you with the details your office needs to notify the people affected."
                ),
                WalletNote(
                    "You're receiving this because you're an administrator of your office on {{ product_name }}."
                )
            ),
            Variables:
            [
                (
                    "discovered_at",
                    VariableType.Date,
                    true,
                    null,
                    "Instante tipado del descubrimiento: Scribe imprime la fecha en la zona de quien lee."
                ),
                ("severity", VariableType.String, true, null, "Código de gravedad: Low, Medium, High o Critical."),
                (
                    "affected_count",
                    VariableType.Number,
                    true,
                    null,
                    "Personas afectadas de esta oficina (solo el conteo)."
                ),
                (
                    "data_encryption",
                    VariableType.String,
                    true,
                    null,
                    "Código de protección: Encrypted, NotEncrypted o KeyCompromised."
                ),
                NoticeProductName,
            ],
            ContentVersion: SecurityIncidentNoticeVersion
        );
}
