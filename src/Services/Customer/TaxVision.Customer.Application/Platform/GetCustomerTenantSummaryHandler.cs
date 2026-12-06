namespace TaxVision.Customer.Application.Platform;

public static class GetCustomerTenantSummaryHandler
{
    public static Task<CustomerTenantSummaryResponse> Handle(
        GetCustomerTenantSummaryQuery query,
        ICustomerPlatformReadService reader,
        CancellationToken ct
    ) => reader.GetTenantSummaryAsync(query.TenantId, ct);
}
