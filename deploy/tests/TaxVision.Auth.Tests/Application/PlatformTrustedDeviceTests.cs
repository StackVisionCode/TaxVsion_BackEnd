using BuildingBlocks.Tenancy;
using TaxVision.Auth.Application.Common;
using TaxVision.Auth.Domain.Mfa;

namespace TaxVision.Auth.Tests.Application;

public sealed class PlatformTrustedDeviceTests
{
    // Los operadores recuerdan el dispositivo como mucho una semana; las oficinas siguen con su política.
    [Fact]
    public void Operators_remember_the_device_for_a_week_at_most()
    {
        Assert.Equal(7, PlatformTrustedDevice.DaysFor(PlatformTenant.Id, 30));
        Assert.Equal(3, PlatformTrustedDevice.DaysFor(PlatformTenant.Id, 3));
        Assert.Equal(30, PlatformTrustedDevice.DaysFor(Guid.NewGuid(), 30));
    }

    [Fact]
    public void A_device_older_than_a_week_no_longer_skips_the_code_for_an_operator()
    {
        var userId = Guid.NewGuid();
        var device = TrustedDevice.Create(PlatformTenant.Id, userId, "hash", null, TimeSpan.FromDays(30));

        Assert.True(PlatformTrustedDevice.StillTrusted(device, userId, PlatformTenant.Id, DateTime.UtcNow));
        Assert.False(PlatformTrustedDevice.StillTrusted(device, userId, PlatformTenant.Id, DateTime.UtcNow.AddDays(8)));
        Assert.True(PlatformTrustedDevice.StillTrusted(device, userId, Guid.NewGuid(), DateTime.UtcNow.AddDays(8)));
        Assert.False(PlatformTrustedDevice.StillTrusted(device, Guid.NewGuid(), PlatformTenant.Id, DateTime.UtcNow));
    }
}
