using System.Reflection;
using BuildingBlocks.Web.RateLimiting;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaxVision.Subscription.Api.Controllers;

namespace TaxVision.Subscription.Tests.Api;

/// <summary>F10: <c>GET /addons/public</c> es anónimo, con caché corta y fuera del límite de frecuencia, como <c>GET /plans</c>.</summary>
public sealed class PublicAddOnsEndpointTests
{
    private static readonly MethodInfo Action = typeof(PublicAddOnsController).GetMethod(
        nameof(PublicAddOnsController.GetPublicAddOns)
    )!;

    [Fact]
    public void It_is_anonymous_and_cached_for_at_most_one_minute()
    {
        Assert.Equal("addons", typeof(PublicAddOnsController).GetCustomAttribute<RouteAttribute>()!.Template);
        Assert.Equal("public", Action.GetCustomAttribute<HttpGetAttribute>()!.Template);
        Assert.NotNull(Action.GetCustomAttribute<AllowAnonymousAttribute>());
        Assert.Null(typeof(PublicAddOnsController).GetCustomAttribute<AuthorizeAttribute>());
        Assert.InRange(Action.GetCustomAttribute<ResponseCacheAttribute>()!.Duration, 1, 60);
        Assert.NotNull(Action.GetCustomAttribute<RateLimitExemptAttribute>());
    }
}
