using BuildingBlocks.RateLimiting;
using Xunit;

namespace TaxVision.BuildingBlocks.Tests.RateLimit;

public sealed class VehiclePhotoRateLimitPolicyTests
{
    // La subida decodifica una imagen: cupo propio, más estricto que mobile.g.vehicle_write.
    [Fact]
    public void Vehicle_photo_write_allows_six_per_minute_per_office_and_user()
    {
        var policy = RateLimitPolicyCatalog.GetByName("mobile.g.vehicle_photo_write");

        Assert.NotNull(policy);
        Assert.Equal(RateLimitCategory.G, policy.Category);
        Assert.Equal(6, policy.BaseQuotaPerMinute);
        Assert.Equal(60, policy.WindowSeconds);
        Assert.Equal(RateLimitPartitionDimension.Tenant | RateLimitPartitionDimension.User, policy.PrimaryPartition);
    }
}
