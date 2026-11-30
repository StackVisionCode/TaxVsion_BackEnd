using TaxVision.Scribe.Domain.Templates;

namespace TaxVision.Scribe.Application.Templates.Seed;

/// <summary>
/// PRC-06: aviso a los administradores de la oficina de que cambia el precio de un add-on o de un tipo de asiento en
/// su próxima renovación. Lo manda la plataforma con su marca (<c>system-base</c>), sin enlaces de acceso a la cuenta,
/// y ninguna oficina puede sustituirlo. Los textos variables (nombre, ciclo, importes) llegan ya en el idioma de quien
/// lee; la fecha llega tipada y Scribe la imprime en la zona de la oficina.
/// </summary>
public static partial class NotificationTemplateSeedSource
{
    /// <summary>v45 (por plantilla): subscription.price_change_scheduled nueva.</summary>
    private const int PriceChangeScheduledVersion = 45;

    private static NotificationTemplateSeed SubscriptionPriceChangeScheduled { get; } =
        new(
            EventKey: "subscription.price_change_scheduled.v1",
            TemplateKey: "subscription.price_change_scheduled",
            Name: "Subscription — Price change scheduled",
            Subject: "Price change for {{ concept_name }} starting {{ effective_date | office_date }}",
            Html: WalletShell(
                """<tr><td style="padding-bottom:2px;font-family:Arial,Helvetica,sans-serif;font-size:11px;line-height:16px;letter-spacing:1.2px;text-transform:uppercase;color:#70869A;mso-line-height-rule:exactly;">Billing</td></tr>"""
                    + """<tr><td style="padding:6px 0 16px 0;"><table role="presentation" width="40" cellpadding="0" cellspacing="0" border="0"><tr><td height="3" bgcolor="#67BAF4" style="background-color:#67BAF4;height:3px;line-height:3px;font-size:0;">&nbsp;</td></tr></table></td></tr>"""
                    + """<tr><td style="padding-bottom:12px;font-family:Arial,Helvetica,sans-serif;font-size:26px;line-height:34px;font-weight:bold;color:#23384B;mso-line-height-rule:exactly;">A price change is coming</td></tr>""",
                WalletParagraph(
                    """Hello. The price of <strong style="color:#23384B;">{{ concept_name }}</strong> on your {{ product_name }} subscription changes with your renewal on <strong style="color:#23384B;">{{ effective_date | office_date }}</strong>."""
                ),
                WalletDetails(
                    WalletRow("Item", "{{ concept_name }}"),
                    WalletRow("Quantity", "{{ quantity }}"),
                    WalletRow("Billing cycle", "{{ billing_cycle }}"),
                    WalletRow("Current price per renewal", "{{ current_amount }}"),
                    WalletRow("New price per renewal", "{{ new_amount }}"),
                    WalletRow("Starting", "{{ effective_date | office_date }}")
                ),
                WalletParagraph(
                    "What you've already paid doesn't change: you keep your current price until that renewal, and your receipts from then on will show the new price."
                ),
                WalletNote("You're receiving this because you manage your office's subscription on {{ product_name }}.")
            ),
            Variables:
            [
                ("concept_name", VariableType.String, true, null, "Nombre comercial del add-on o del tipo de asiento."),
                ("quantity", VariableType.String, true, "1", "Unidades afectadas."),
                ("billing_cycle", VariableType.String, true, null, "Ciclo ya en el idioma de quien lee."),
                ("current_amount", VariableType.String, true, null, "Precio actual por renovación, ya formateado."),
                ("new_amount", VariableType.String, true, null, "Precio nuevo por renovación, ya formateado."),
                ("effective_date", VariableType.Date, true, null, "Primera renovación con el precio nuevo."),
                // Tupla en línea: el orden de los inicializadores entre archivos parciales no está garantizado.
                (
                    "product_name",
                    VariableType.String,
                    false,
                    "TaxOffix",
                    "Branding del producto (lo inyecta el renderer desde PlatformSettings)."
                ),
            ],
            ContentVersion: PriceChangeScheduledVersion
        );
}
