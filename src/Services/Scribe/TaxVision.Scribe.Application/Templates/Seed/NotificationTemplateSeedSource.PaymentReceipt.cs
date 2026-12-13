using TaxVision.Scribe.Domain.Templates;

namespace TaxVision.Scribe.Application.Templates.Seed;

public static partial class NotificationTemplateSeedSource
{
    /// <summary>v68 (por plantilla): subscription.payment_receipt nueva (F59).</summary>
    private const int PaymentReceiptVersion = 68;

    /// <summary>Recibo de un cobro: recarga, complemento, asientos o plan. Lleva al historial, donde está el PDF.</summary>
    private static NotificationTemplateSeed SubscriptionPaymentReceipt { get; } =
        new(
            EventKey: "subscription.payment_receipt.v1",
            TemplateKey: "subscription.payment_receipt",
            Name: "Suscripción — Recibo de un cobro",
            Subject: "Your {{ product_name }} payment receipt",
            Html: """
            <table role="presentation" width="100%" cellpadding="0" cellspacing="0" border="0">
              <tr><td style="padding-bottom:2px;font-family:Arial,Helvetica,sans-serif;font-size:11px;line-height:16px;letter-spacing:1.2px;text-transform:uppercase;color:#70869A;mso-line-height-rule:exactly;">Billing</td></tr>
              <tr><td style="padding:6px 0 16px 0;"><table role="presentation" width="40" cellpadding="0" cellspacing="0" border="0"><tr><td height="3" bgcolor="#67BAF4" style="background-color:#67BAF4;height:3px;line-height:3px;font-size:0;">&nbsp;</td></tr></table></td></tr>
              <tr><td style="padding-bottom:18px;font-family:Arial,Helvetica,sans-serif;font-size:26px;line-height:34px;font-weight:bold;letter-spacing:-0.4px;color:#23384B;mso-line-height-rule:exactly;">Payment received</td></tr>
              <tr><td style="padding-bottom:6px;font-family:Arial,Helvetica,sans-serif;font-size:15px;line-height:24px;color:#496174;mso-line-height-rule:exactly;">Hi <strong style="color:#23384B;">{{ first_name }}</strong>, we received your payment of <strong style="color:#1E466B;">{{ amount }}</strong> for <strong style="color:#1E466B;">{{ item_description }}</strong>{% if date_charged != blank %} on <strong style="color:#23384B;">{{ date_charged | office_date }}</strong>{% endif %}.</td></tr>
              {% if discount_label != blank %}
              <tr><td style="padding-bottom:6px;font-family:Arial,Helvetica,sans-serif;font-size:15px;line-height:24px;color:#496174;mso-line-height-rule:exactly;">Includes your <strong style="color:#23384B;">{{ discount_label }}</strong> discount (&minus;{{ discount_amount }}).</td></tr>
              {% endif %}
              <tr>
                <td align="left" style="padding:22px 0 4px 0;">
                  <table role="presentation" cellpadding="0" cellspacing="0" border="0" style="display:inline-block;"><tr><td align="center" bgcolor="#1E466B" style="background-color:#1E466B;border-radius:10px;"><a href="{{ receipt_url }}" target="_blank" style="display:inline-block;padding:12px 24px;font-family:Arial,Helvetica,sans-serif;font-size:14px;line-height:18px;font-weight:bold;color:#FFFFFF;text-decoration:none;border-radius:10px;">View billing history</a></td></tr></table>
                </td>
              </tr>
              <tr><td style="padding-top:18px;font-family:Arial,Helvetica,sans-serif;font-size:12px;line-height:19px;color:#70869A;mso-line-height-rule:exactly;">You can download the PDF receipt from your billing history at any time.</td></tr>
            </table>
            """,
            Variables:
            [
                ("first_name", VariableType.String, true, null, "Nombre del admin/owner del tenant."),
                ("amount", VariableType.String, true, null, "Importe cobrado con su moneda."),
                ("item_description", VariableType.String, true, "your subscription", "Qué se cobró."),
                ("date_charged", VariableType.Date, false, null, "Día del cobro."),
                ("discount_amount", VariableType.String, false, null, "Descuento con su moneda; vacío sin descuento."),
                ("discount_label", VariableType.String, false, null, "Código enmascarado y beneficio del descuento."),
                ("receipt_url", VariableType.Url, true, null, "Historial de cobros del Account."),
                (
                    "product_name",
                    VariableType.String,
                    false,
                    "TaxOffix",
                    "Branding del producto (lo inyecta el renderer desde PlatformSettings)."
                ),
            ],
            ContentVersion: PaymentReceiptVersion
        );
}
