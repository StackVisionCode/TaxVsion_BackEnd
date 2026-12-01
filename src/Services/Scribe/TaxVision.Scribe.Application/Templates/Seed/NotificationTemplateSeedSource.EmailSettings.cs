using TaxVision.Scribe.Domain.Templates;

namespace TaxVision.Scribe.Application.Templates.Seed;

/// <summary>
/// Inv. 03: el correo de prueba de la marca de correo (SCR-PB, <c>SystemBranded</c> sobre <c>tenant-base</c>, sin
/// enlaces con token) y el aviso de verificación por cuestionario (KBA) de firma, que antes se armaba en código fuera
/// de Scribe (F7, <c>SystemOnly</c>). Bilingües en/es.
/// </summary>
public static partial class NotificationTemplateSeedSource
{
    /// <summary>v43 (por plantilla): email.branding_test.v1 y sig.kba_challenge.v1 nuevas.</summary>
    private const int EmailSettingsVersion = 43;

    /// <summary>
    /// F7: plantillas sin disparador retiradas del código. Sus filas no se borran: el seeder las marca
    /// <c>Deprecated</c>.
    /// </summary>
    public static readonly IReadOnlyList<string> RetiredTemplateKeys =
    [
        "sig.certificate.v1",
        "subscription.payment_failed",
    ];

    /// <summary>Claves que no se listan en «Email templates»: no las dispara un evento del negocio.</summary>
    public static readonly IReadOnlySet<string> NotInCatalog = new HashSet<string>(StringComparer.Ordinal)
    {
        "email.branding_test.v1",
    };

    private static NotificationTemplateSeed EmailBrandingTest { get; } =
        new(
            EventKey: "email.branding_test.v1",
            TemplateKey: "email.branding_test.v1",
            Name: "Email settings — Branding test email",
            Subject: "{% if language == 'Es' %}Correo de prueba de tu marca{% else %}Your email branding test{% endif %}",
            Html: WalletShell(
                CampaignsHeaderless(
                    "{% if language == 'Es' %}Así se ven tus correos{% else %}This is how your emails look{% endif %}"
                ),
                WalletParagraph(
                    "{% if language == 'Es' %}Este es un correo de prueba con la marca de {{ tenant_name }}. Tus clientes ven este diseño en los correos que les envías.{% else %}This is a test email with the branding of {{ tenant_name }}. Your clients see this design in the emails you send them.{% endif %}"
                ),
                WalletNote(
                    "{% if language == 'Es' %}Solo te lo enviamos a ti porque lo pediste desde Configuración.{% else %}We sent it only to you because you asked for it in Settings.{% endif %}"
                )
            ),
            Variables:
            [
                Language,
                ("tenant_name", VariableType.String, false, null, "Nombre de la oficina; lo pone el renderer."),
            ],
            ContentVersion: EmailSettingsVersion
        );

    private static NotificationTemplateSeed SignatureKbaChallenge { get; } =
        new(
            EventKey: "sig.kba_challenge_issued.v1",
            TemplateKey: "sig.kba_challenge.v1",
            Name: "Signature — Identity verification questionnaire",
            Subject: "{% if language == 'Es' %}Verificación de identidad requerida{% else %}Identity verification required{% endif %}",
            Html: WalletShell(
                CampaignsHeaderless(
                    "{% if language == 'Es' %}Verifica tu identidad{% else %}Verify your identity{% endif %}"
                ),
                WalletParagraph(
                    "{% if language == 'Es' %}Hola {{ full_name }}, antes de firmar necesitas completar un cuestionario de verificación de identidad.{% else %}Hi {{ full_name }}, before you sign you need to complete an identity verification questionnaire.{% endif %}"
                ),
                WalletNote(
                    "{% if language == 'Es' %}Si no esperabas este correo, puedes ignorarlo.{% else %}If you weren't expecting this email, you can ignore it.{% endif %}"
                )
            ),
            Variables: [Language, ("full_name", VariableType.String, true, null, "Nombre del firmante.")],
            ContentVersion: EmailSettingsVersion
        );

    private static string CampaignsHeaderless(string title) =>
        $"""<tr><td style="padding-bottom:12px;font-family:Arial,Helvetica,sans-serif;font-size:26px;line-height:34px;font-weight:bold;color:#23384B;mso-line-height-rule:exactly;">{title}</td></tr>""";
}
