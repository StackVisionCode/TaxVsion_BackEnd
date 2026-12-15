using TaxVision.Scribe.Domain.Templates;

namespace TaxVision.Scribe.Application.Templates.Seed;

/// <summary>
/// PW-05 (D-20): TaxOffix propuso un cambio de plan y la oficina lo aprueba o rechaza en el CRM; nada se cobra antes.
/// CP-03 (D-12): la oficina canceló o no pagó y se cierra en la fecha indicada (avisos a 30, 7 y 1 día; a 7 y 1 si venció
/// la prueba sin pago, D-78). Hasta entonces exporta desde la pantalla de bloqueo. Plantillas de sistema; las fechas
/// llegan tipadas.
/// </summary>
public static partial class NotificationTemplateSeedSource
{
    /// <summary>v57 (por plantilla): plantillas nuevas.</summary>
    private const int SubscriptionEndingVersion = 57;

    /// <summary>v58: el aviso de cierre manda a exportar desde la pantalla y distingue la prueba vencida.</summary>
    private const int OfficeClosureNoticeVersion = 70;

    private static NotificationTemplateSeed SubscriptionOperatorPlanChangeProposed { get; } =
        new(
            EventKey: "subscription.operator_plan_change_proposed.v1",
            TemplateKey: "subscription.operator_plan_change_proposed",
            Name: "Suscripción — Cambio de plan propuesto por TaxOffix",
            Subject: "A plan change is waiting for your approval",
            Html: WalletShell(
                NoticeHeader("Billing", "#67BAF4", "A plan change is waiting for your approval"),
                WalletParagraph(
                    """Hi <strong style="color:#23384B;">{{ first_name }}</strong>, {{ product_name }} proposed a change to your office's plan. Nothing is charged and your plan stays the same unless an administrator approves it in Plans."""
                ),
                WalletDetails(
                    WalletRow("New plan", "{{ item_description }}"),
                    WalletRow("Amount", "${{ amount }} per {{ cadence }}"),
                    WalletRow("Approve by", "{{ access_ends_date | office_date }}")
                ),
                WalletParagraph("If nobody approves it by that date, it expires and nothing changes."),
                WalletButton("{{ manage_url }}", "Review the change"),
                WalletNote("You're receiving this because you manage your office's subscription on {{ product_name }}.")
            ),
            Variables:
            [
                ("first_name", VariableType.String, true, null, "Nombre del admin/owner del tenant."),
                ("item_description", VariableType.String, true, "the proposed plan", "Plan propuesto."),
                ("amount", VariableType.String, true, null, "Importe de la vista previa, sin símbolo."),
                ("cadence", VariableType.String, true, "month", "month o year."),
                ("access_ends_date", VariableType.Date, true, null, "Fecha límite para aprobar, tipada."),
                ("manage_url", VariableType.Url, true, null, "Manage subscription de la oficina."),
                NoticeProductName,
            ],
            ContentVersion: SubscriptionEndingVersion
        );

    private static NotificationTemplateSeed SubscriptionOfficeClosureNotice { get; } =
        new(
            EventKey: "subscription.office_closure_notice_due.v1",
            TemplateKey: "subscription.office_closure_notice_due",
            Name: "Suscripción — Aviso de cierre de la oficina",
            Subject: "Your office on {{ product_name }} will be closed on {{ closes_date }}",
            Html: WalletShell(
                NoticeHeader("Account", "#B42318", "Your office will be closed"),
                WalletParagraph(
                    "{% if is_trial_ended %}Your office's free trial ended without a payment{% elsif is_non_payment %}Your office's subscription hasn't been paid{% else %}Your office's subscription was cancelled{% endif %}, so the office will be closed on {{ closes_date }}. To keep it, {% if is_trial_ended %}choose a plan and pay for it{% else %}renew the subscription{% endif %} before that date."
                ),
                WalletDetails(
                    WalletRow("Closing date", "{{ closes_date }}"),
                    WalletRow("Days left", "{{ days_before }}")
                ),
                WalletParagraph(
                    "Until that date, an administrator can sign in and request a copy of the office's data with Request data export, on the screen that says the office is inactive. We review the request and then the downloads open. After the closure, its data is permanently deleted as scheduled, except the records we must keep by law."
                ),
                WalletNote("You're receiving this because you manage this office on {{ product_name }}.")
            ),
            Variables:
            [
                ("is_non_payment", VariableType.Bool, true, "false", "Si el cierre es por falta de pago."),
                ("is_trial_ended", VariableType.Bool, false, "false", "Si la prueba gratuita venció sin pago (D-78)."),
                ("closes_date", VariableType.Date, true, null, "Fecha tipada del cierre."),
                ("days_before", VariableType.String, true, null, "Días que faltan: 30, 7 o 1."),
                NoticeProductName,
            ],
            ContentVersion: OfficeClosureNoticeVersion
        );
}
