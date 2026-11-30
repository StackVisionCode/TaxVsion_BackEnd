namespace TaxVision.Subscription.Application.Usage;

public static class UsageCacheKeys
{
    public static string MyUsage(Guid tenantId, bool commercial) =>
        $"subscription:usage:{tenantId}:{(commercial ? "billing" : "basic")}";
}
