using BuildingBlocks.Entitlements;
using TaxVision.CloudStorage.Infrastructure.Quotas;
using Xunit;

namespace TaxVision.CloudStorage.Tests.Quotas;

/// <summary>Inv. 08 F3: CloudStorage anuncia su cupo vendible como Enforce, y es el dueño que dice el registro.</summary>
public sealed class CloudStorageQuotaModesTests
{
    [Fact]
    public void The_sellable_quota_is_announced_as_enforced_by_its_owner()
    {
        var mode = Assert.Single(CloudStorageQuotaModes.Current);

        Assert.Equal("Enforce", mode.Mode);
        Assert.Equal(EntitlementKeyRegistry.Find(mode.Key)!.OwnerContext, mode.OwnerContext);
    }
}
