using BuildingBlocks.Web.ActorTypeAuthorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static TaxVision.BuildingBlocks.Tests.ActorTypeAuthorization.PlatformBypassTestKit;

namespace TaxVision.BuildingBlocks.Tests.ActorTypeAuthorization;

/// <summary>V2-F1-L14: lector del modo del «pasa todo» con caché de 30 s y último valor conocido.</summary>
[Collection(AuthorizationMetricsCollection.Name)]
public sealed class PlatformBypassModeTests
{
    [Fact]
    public void Without_a_value_the_mode_is_legacy()
    {
        Assert.Equal(PlatformBypassLevel.Legacy, Mode(new FixedSource(null)).Current);
    }

    [Fact]
    public void Default_mode_comes_from_configuration()
    {
        Assert.Equal(PlatformBypassLevel.Observe, Mode(new FixedSource(null), defaultMode: "Observe").Current);
    }

    [Fact]
    public void Reads_the_global_mode()
    {
        Assert.Equal(PlatformBypassLevel.Enforce, Mode(new FixedSource(Json("Enforce"))).Current);
    }

    [Fact]
    public void Service_mode_overrides_the_global_mode()
    {
        Assert.Equal(PlatformBypassLevel.Observe, Mode(new FixedSource(Json("Enforce", "Observe"))).Current);
    }

    [Fact]
    public void Value_is_cached_for_30_seconds()
    {
        var source = new FixedSource(Json("Observe"));
        var time = new ManualTime();
        var mode = Mode(source, time);

        Assert.Equal(PlatformBypassLevel.Observe, mode.Current);
        source.Value = Json("Enforce");
        time.Advance(TimeSpan.FromSeconds(29));
        Assert.Equal(PlatformBypassLevel.Observe, mode.Current);
        time.Advance(TimeSpan.FromSeconds(2));
        Assert.Equal(PlatformBypassLevel.Enforce, mode.Current);
        Assert.Equal(2, source.Reads);
    }

    [Fact]
    public void Redis_down_keeps_last_known_mode()
    {
        var source = new FixedSource(Json("Observe"));
        var time = new ManualTime();
        var mode = Mode(source, time);
        Assert.Equal(PlatformBypassLevel.Observe, mode.Current);

        source.Fail = true;
        time.Advance(TimeSpan.FromSeconds(31));

        Assert.Equal(PlatformBypassLevel.Observe, mode.Current);
    }

    [Fact]
    public void Invalid_value_keeps_last_known_mode()
    {
        var source = new FixedSource(Json("Observe"));
        var time = new ManualTime();
        var mode = Mode(source, time);
        Assert.Equal(PlatformBypassLevel.Observe, mode.Current);

        source.Value = "not json";
        time.Advance(TimeSpan.FromSeconds(31));

        Assert.Equal(PlatformBypassLevel.Observe, mode.Current);
    }

    [Fact]
    public void Actor_type_authorization_registers_the_mode_in_legacy_without_redis()
    {
        var services = new ServiceCollection()
            .AddLogging()
            .AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        services.AddControllers().AddActorTypeAuthorization();

        using var provider = services.BuildServiceProvider();

        Assert.Equal(PlatformBypassLevel.Legacy, provider.GetRequiredService<PlatformBypassMode>().Current);
    }

    [Fact]
    public void Would_deny_is_logged_without_personal_data()
    {
        var logger = new CollectingLogger<PlatformBypassMode>();
        var mode = Mode(PlatformBypassLevel.Observe, logger);
        var userId = Guid.NewGuid();

        mode.RecordWouldDeny("1", userId, "customers.view", "customers/{id}");

        var message = Assert.Single(logger.Messages);
        Assert.Contains("authz.platform_bypass.would_deny", message);
        Assert.Contains("customers.view", message);
        Assert.Contains(userId.ToString(), message);
    }

    [Fact]
    public void Would_deny_without_route_takes_the_current_endpoint_route()
    {
        var logger = new CollectingLogger<PlatformBypassMode>();
        var context = new DefaultHttpContext();
        context.SetEndpoint(
            new RouteEndpoint(
                _ => Task.CompletedTask,
                RoutePatternFactory.Parse("customers/{id}"),
                0,
                EndpointMetadataCollection.Empty,
                "customers"
            )
        );
        var mode = Mode(
            new FixedSource(Json("Observe")),
            logger: logger,
            httpContext: new HttpContextAccessor { HttpContext = context }
        );

        mode.RecordWouldDeny("1", Guid.NewGuid(), "customers.view", route: null);

        Assert.Contains("route=customers/{id}", Assert.Single(logger.Messages));
    }
}
