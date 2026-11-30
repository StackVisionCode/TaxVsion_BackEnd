using TaxVision.Subscription.Domain.Entitlements;
using TaxVision.Subscription.Domain.Plans;

namespace TaxVision.Subscription.Tests.Domain;

/// <summary>COM-007: el valor de plataforma de las solicitudes de firma es ilimitado; nadie gana un tope al desplegar.</summary>
public sealed class SignatureRequestsQuotaCatalogTests
{
    [Fact]
    public void The_platform_value_is_unlimited()
    {
        var seed = Assert.Single(
            EntitlementKeyCatalog.PlatformDefaults,
            seed => seed.Key == SignatureEntitlementCatalog.RequestsPerPeriod
        );

        Assert.Equal("signature.requests_per_period", seed.Key);
        Assert.Equal(EntitlementValueType.Int, seed.ValueType);
        Assert.Equal("unlimited", seed.DefaultValue);
    }

    [Fact]
    public void The_unlimited_platform_value_passes_the_plan_validation()
    {
        Assert.True(
            EntitlementValueRules
                .Check(
                    SignatureEntitlementCatalog.RequestsPerPeriod,
                    "unlimited",
                    EntitlementValueRules.PlanEntitlementCodes
                )
                .IsSuccess
        );
    }
}
