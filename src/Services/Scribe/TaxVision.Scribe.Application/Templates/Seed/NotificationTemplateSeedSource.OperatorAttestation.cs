using TaxVision.Scribe.Domain.Templates;

namespace TaxVision.Scribe.Application.Templates.Seed;

/// <summary>
/// DV2-22: un operador de plataforma debe firmar la versión vigente del aviso de confidencialidad. Solo lleva el
/// número de versión y el enlace a la consola, nunca el texto del aviso. Plantilla de sistema; nadie la sustituye.
/// </summary>
public static partial class NotificationTemplateSeedSource
{
    /// <summary>v47 (por plantilla): plantilla nueva de la solicitud de firma del aviso.</summary>
    private const int OperatorAttestationVersion = 47;

    private static NotificationTemplateSeed OperatorAttestationRequested { get; } =
        new(
            EventKey: "auth.operator_attestation_requested.v1",
            TemplateKey: "auth.operator_attestation_requested",
            Name: "Platform — Confidentiality notice to sign",
            Subject: "Sign the confidentiality notice",
            Html: WalletShell(
                NoticeHeader("Security", "#D97706", "Sign the confidentiality notice"),
                WalletParagraph(
                    "Version <strong style=\"color:#23384B;\">{{ notice_version }}</strong> of the taxpayer information confidentiality notice was published."
                ),
                WalletParagraph(
                    "Read it and sign it to keep using the {{ product_name }} platform console. Until you sign, the console only shows the notice."
                ),
                "{% if console_url %}" + WalletButton("{{ console_url }}", "Open the console") + "{% endif %}",
                WalletNote("You're receiving this because you're a platform operator on {{ product_name }}.")
            ),
            Variables:
            [
                ("notice_version", VariableType.Number, true, null, "Número de la versión publicada del aviso."),
                (
                    "console_url",
                    VariableType.Url,
                    false,
                    null,
                    "La consola de plataforma; sin ella el correo sale sin botón."
                ),
                NoticeProductName,
            ],
            ContentVersion: OperatorAttestationVersion
        );
}
