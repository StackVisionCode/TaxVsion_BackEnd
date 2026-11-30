using System.Reflection;
using BuildingBlocks.RateLimiting;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.RateLimiting;
using TaxVision.Signature.Api.Controllers;

namespace TaxVision.Signature.Tests.RateLimiting;

/// <summary>La verificación pública es anónima y la frena su propia política del catálogo, por IP.</summary>
public sealed class PublicVerificationRateLimitTests
{
    [Fact]
    public void Verify_endpoint_uses_the_catalog_policy_partitioned_by_ip()
    {
        var policy = RateLimitPolicyCatalog.GetByName(PublicVerificationController.RateLimitPolicy);
        var action = typeof(PublicVerificationController).GetMethod(nameof(PublicVerificationController.Verify))!;

        Assert.Equal(RateLimitPartitionDimension.Ip, policy.PrimaryPartition);
        Assert.Equal(
            PublicVerificationController.RateLimitPolicy,
            action.GetCustomAttribute<EnableRateLimitingAttribute>()!.PolicyName
        );
        Assert.NotNull(typeof(PublicVerificationController).GetCustomAttribute<AllowAnonymousAttribute>());
    }
}
