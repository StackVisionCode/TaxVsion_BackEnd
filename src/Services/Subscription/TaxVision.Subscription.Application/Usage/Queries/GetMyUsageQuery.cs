namespace TaxVision.Subscription.Application.Usage.Queries;

/// <summary>Consumo de la oficina del token. <paramref name="IncludeCommercialDetail"/> = el actor tiene <c>billing.view</c>.</summary>
public sealed record GetMyUsageQuery(Guid TenantId, bool IncludeCommercialDetail);
