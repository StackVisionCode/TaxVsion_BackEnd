using TaxVision.Scribe.Domain.Templates;

namespace TaxVision.Scribe.Application.Templates.Seed;

/// <summary>
/// V2-F6-L17: aviso al dueño o administrador de la oficina de que la plataforma extendió su período pagado, con la nueva
/// fecha de fin. La fecha llega tipada y Scribe la imprime en la zona de la oficina. Plantilla de sistema.
/// </summary>
public static partial class NotificationTemplateSeedSource
{
    /// <summary>v50 (por plantilla): plantilla nueva de la extensión de período.</summary>
    private const int PeriodExtendedVersion = 50;

    private static NotificationTemplateSeed SubscriptionPeriodExtended { get; } =
        new(
            EventKey: "subscription.period_extended.v1",
            TemplateKey: "subscription.period_extended",
            Name: "Suscripción — Período extendido",
            Subject: "Your {{ product_name }} subscription was extended",
            Html: WalletShell(
                NoticeHeader("Billing", "#67BAF4", "Your subscription was extended"),
                WalletParagraph(
                    """Hi <strong style="color:#23384B;">{{ first_name }}</strong>, we extended your <strong style="color:#1E466B;">{{ plan_name }}</strong> plan at no cost. Your current period now ends on <strong style="color:#1E466B;">{{ access_ends_date | office_date }}</strong>, and your next renewal moves to that date."""
                ),
                WalletButton("{{ manage_url }}", "Review my subscription"),
                WalletNote("You're receiving this because you manage your office's subscription on {{ product_name }}.")
            ),
            Variables:
            [
                ("first_name", VariableType.String, true, null, "Nombre del admin/owner del tenant."),
                ("plan_name", VariableType.String, true, "your plan", "Nombre del plan."),
                ("access_ends_date", VariableType.Date, true, null, "Nueva fecha de fin del período, tipada."),
                ("manage_url", VariableType.Url, true, null, "Manage subscription de la oficina."),
                NoticeProductName,
            ],
            ContentVersion: PeriodExtendedVersion
        );
}
