using BuildingBlocks.Entitlements;
using Xunit;

namespace TaxVision.BuildingBlocks.Tests.Entitlements;

/// <summary>COM-005: una sola feature para Google Drive, OneDrive y Dropbox, de CloudStorage, que se puede vender.</summary>
public sealed class ExternalDriveEntitlementKeyTests
{
    [Fact]
    public void External_drive_is_a_cloud_storage_feature_sold_as_an_add_on()
    {
        var descriptor = EntitlementKeyRegistry.Find("feature.external_drive")!;

        Assert.Equal(EntitlementKind.Feature, descriptor.Kind);
        Assert.Equal(EntitlementDataType.Bool, descriptor.ValueType);
        Assert.Equal(EntitlementAddOnRule.Or, descriptor.AddOnRule);
        Assert.Equal("CloudStorage", descriptor.OwnerContext);
        Assert.False(descriptor.AllowsUnlimited);
        Assert.Equal("External Drive", descriptor.Labels.En.Name);
    }
}
