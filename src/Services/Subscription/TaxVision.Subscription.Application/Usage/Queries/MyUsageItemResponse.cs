namespace TaxVision.Subscription.Application.Usage.Queries;

/// <summary>
/// Una clave medible de la oficina. <see cref="Used"/> y <see cref="Reserved"/> son null mientras su servicio dueño
/// no publique consumo. Los cinco últimos campos son comerciales: solo viajan con <c>billing.view</c>.
/// </summary>
public sealed record MyUsageItemResponse(
    string Key,
    string Kind,
    string? Unit,
    UsageValueResponse Value,
    long? Used,
    long? Reserved,
    long? Remaining,
    DateTime? PeriodStartUtc,
    DateTime? ResetsAtUtc,
    string Source,
    DateTime? MeasuredAtUtc,
    bool? CanPurchaseMore,
    IReadOnlyList<string>? PurchasableAddOnCodes,
    string? PlanValue,
    string? AddOnsValue,
    DateTime? OverrideExpiresAtUtc
);
