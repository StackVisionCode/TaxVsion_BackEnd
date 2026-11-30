using BuildingBlocks.RateLimiting;
using Xunit;

namespace TaxVision.BuildingBlocks.Tests.RateLimit;

/// <summary>
/// "¿La oficina tiene esta feature?" para procesos automáticos. El modo de fallo sale del registro de claves:
/// una feature <c>Closed</c> sin proyección o sin dato se deniega; nunca se da por falta de dato.
/// </summary>
public sealed class TenantFeatureAccessTests
{
    private const string ClosedFeature = "communication.recording_enabled";

    [Fact]
    public async Task A_closed_feature_without_projection_is_denied()
    {
        var access = new TenantFeatureAccess(new Reader(null));

        Assert.False(await access.HasFeatureAsync(Guid.NewGuid(), ClosedFeature));
    }

    [Fact]
    public async Task A_closed_feature_missing_from_the_snapshot_is_denied()
    {
        var access = new TenantFeatureAccess(new Reader(new Dictionary<string, string> { ["seats.max"] = "3" }));

        Assert.False(await access.HasFeatureAsync(Guid.NewGuid(), ClosedFeature));
    }

    [Theory]
    [InlineData("True", true)]
    [InlineData("true", true)]
    [InlineData("False", false)]
    [InlineData("not-a-bool", false)]
    public async Task The_snapshot_value_decides(string raw, bool expected)
    {
        var access = new TenantFeatureAccess(new Reader(new Dictionary<string, string> { [ClosedFeature] = raw }));

        Assert.Equal(expected, await access.HasFeatureAsync(Guid.NewGuid(), ClosedFeature));
    }

    [Theory]
    [InlineData("feature.unknown")]
    [InlineData("seats.max")]
    public async Task A_key_that_is_not_a_registered_feature_is_denied(string key)
    {
        var access = new TenantFeatureAccess(new Reader(new Dictionary<string, string> { [key] = "True" }));

        Assert.False(await access.HasFeatureAsync(Guid.NewGuid(), key));
    }

    private sealed class Reader(IReadOnlyDictionary<string, string>? values) : ITenantEntitlementValuesReader
    {
        public Task<IReadOnlyDictionary<string, string>?> GetEntitlementValuesAsync(
            Guid tenantId,
            CancellationToken ct = default
        ) => Task.FromResult(values);
    }
}
