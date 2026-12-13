using System.Globalization;
using TaxVision.Notification.Application.Abstractions;

namespace TaxVision.Notification.Application.Common;

/// <summary>Qué se cobró, en el idioma de quien lee. El plan y el complemento van con su nombre comercial.</summary>
public static class ChargeItemNames
{
    public static string Describe(string? paymentType, string? commercialName, int? quantity, RecipientLocale locale)
    {
        var key = paymentType switch
        {
            "SubscriptionRenewal" or "SubscriptionRenewalCheckout" => "charge_item.subscription_renewal",
            "SeatRenewal" => "charge_item.seat_renewal",
            "SeatsPurchaseCharge" => "charge_item.seats_purchase",
            "AddOnRenewal" or "AddOnPurchaseCharge" => "charge_item.add_on",
            "PlanChangeCharge" or "PlanChangeCheckout" => "charge_item.plan_change",
            "WalletTopUp" => "charge_item.wallet_top_up",
            _ => "charge_item.other",
        };
        if (key is "charge_item.add_on" or "charge_item.plan_change" && !string.IsNullOrWhiteSpace(commercialName))
            return commercialName;

        var name = EmailText.For(key, locale);
        return quantity is > 1 ? $"{name} × {quantity.Value.ToString(CultureInfo.InvariantCulture)}" : name;
    }
}
