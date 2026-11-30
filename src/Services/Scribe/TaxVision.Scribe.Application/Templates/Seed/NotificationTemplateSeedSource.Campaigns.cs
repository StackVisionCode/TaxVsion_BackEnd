using TaxVision.Scribe.Domain.Templates;

namespace TaxVision.Scribe.Application.Templates.Seed;

/// <summary>
/// Correo de Campaigns al dueño y a quien administra campañas: se agotó la cuota gratuita del mes de Push o In-App
/// (PB2). Lo manda la plataforma, sobre <c>system-base</c>; sin enlaces de acceso a la cuenta. La fecha del reinicio
/// llega tipada y Scribe la imprime en la zona de quien lee.
/// </summary>
public static partial class NotificationTemplateSeedSource
{
    /// <summary>v42 (por plantilla): campaigns.channel_quota_reached nueva.</summary>
    private const int CampaignChannelQuotaVersion = 42;

    private const string CampaignsAudienceNote =
        "You're receiving this because you manage campaigns for your office on {{ product_name }}.";

    private static NotificationTemplateSeed CampaignChannelQuotaReached { get; } =
        new(
            EventKey: "campaigns.channel_quota_reached.v1",
            TemplateKey: "campaigns.channel_quota_reached",
            Name: "Campaigns — Free channel quota used up",
            Subject: "Your free {{ channel_label }} messages for this month are used up",
            Html: WalletShell(
                CampaignsHeader("Your free {{ channel_label }} messages are used up"),
                WalletParagraph(
                    "Your office used all <strong style=\"color:#23384B;\">{{ limit_label }}</strong> free {{ channel_label }} messages for campaigns this month."
                ),
                WalletParagraph(
                    "New campaigns won't send {{ channel_label }} messages until your limit resets on <strong style=\"color:#23384B;\">{{ resets_at }}</strong>. Email and text messages keep sending."
                ),
                WalletButton("{{ campaigns_url }}", "Open Campaigns"),
                WalletNote("Need more? Contact support. " + CampaignsAudienceNote)
            ),
            Variables:
            [
                ("channel_label", VariableType.String, true, null, "Canal tal como lo lee la oficina (push o in-app)."),
                ("limit_label", VariableType.String, true, null, "Cuota del mes ya formateada (100,000)."),
                (
                    "resets_at",
                    VariableType.Date,
                    true,
                    null,
                    "Instante tipado del reinicio: Scribe imprime la fecha en la zona de quien lee."
                ),
                ("campaigns_url", VariableType.Url, true, null, "Campaigns en el CRM de la oficina."),
                // Literal y no WalletProductName: el orden de inicio de los estáticos entre archivos parciales no está fijo.
                (
                    "product_name",
                    VariableType.String,
                    false,
                    "TaxOffix",
                    "Branding del producto (lo inyecta el renderer desde PlatformSettings)."
                ),
            ],
            ContentVersion: CampaignChannelQuotaVersion
        );

    private static string CampaignsHeader(string title) =>
        """<tr><td style="padding-bottom:2px;font-family:Arial,Helvetica,sans-serif;font-size:11px;line-height:16px;letter-spacing:1.2px;text-transform:uppercase;color:#70869A;mso-line-height-rule:exactly;">Campaigns</td></tr>"""
        + """<tr><td style="padding:6px 0 16px 0;"><table role="presentation" width="40" cellpadding="0" cellspacing="0" border="0"><tr><td height="3" bgcolor="#D97706" style="background-color:#D97706;height:3px;line-height:3px;font-size:0;">&nbsp;</td></tr></table></td></tr>"""
        + $"""<tr><td style="padding-bottom:12px;font-family:Arial,Helvetica,sans-serif;font-size:26px;line-height:34px;font-weight:bold;color:#23384B;mso-line-height-rule:exactly;">{title}</td></tr>""";
}
