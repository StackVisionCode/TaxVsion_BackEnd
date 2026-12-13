namespace TaxVision.Subscription.Domain.Settings;

/// <summary>
/// Actualización parcial de <see cref="SubscriptionTenantSettings"/>. Cada campo nulo
/// significa "no tocar"; un valor presente reemplaza el actual tras pasar la validación.
/// </summary>
public sealed record SubscriptionSettingsPatch(
    int? MaxSeatsAllowed = null,
    bool ClearMaxSeatsAllowed = false,
    bool? AllowAddons = null,
    bool? PauseSeatRenewalsWhenBaseSuspended = null
);
