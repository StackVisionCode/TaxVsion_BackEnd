namespace TaxVision.Subscription.Application.Usage;

/// <summary>
/// Desglose comercial de una clave (solo con <c>billing.view</c>): valor de la edición contratada, aporte combinado
/// de los add-ons activos y add-ons de cuota a la venta que la amplían.
/// </summary>
public sealed record UsageCommercialDetail(
    string? PlanValue,
    string? AddOnsValue,
    IReadOnlyList<string> PurchasableAddOnCodes
);
