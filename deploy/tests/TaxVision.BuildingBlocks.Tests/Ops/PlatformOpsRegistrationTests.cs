using BuildingBlocks.Web.Ops;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using StackExchange.Redis;
using Xunit;

namespace TaxVision.BuildingBlocks.Tests.Ops;

/// <summary>
/// <c>AddPlatformOps</c> con <c>ConnectionStrings:Redis</c> en blanco: la cadena vacía cuenta como ausente; fuera de
/// Development falla con un mensaje claro y en Development cae a localhost.
/// </summary>
public sealed class PlatformOpsRegistrationTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Missing_redis_outside_development_fails_with_a_clear_message(string? redis)
    {
        var services = Services(Environments.Production);

        var error = Assert.Throws<InvalidOperationException>(() =>
            services.AddPlatformOps(Configuration(redis), "tenant")
        );

        Assert.Contains("ConnectionStrings:Redis", error.Message);
        Assert.Contains("tenant", error.Message);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Missing_redis_in_development_falls_back_to_localhost(string? redis)
    {
        var services = Services(Environments.Development);

        services.AddPlatformOps(Configuration(redis), "tenant");

        Assert.Contains(services, d => d.ServiceType == typeof(IConnectionMultiplexer));
    }

    [Fact]
    public void Blank_redis_is_ignored_when_the_service_already_registered_its_connection()
    {
        var services = Services(Environments.Production);
        IConnectionMultiplexer? existing = null;
        services.AddSingleton<IConnectionMultiplexer>(_ => existing!);

        services.AddPlatformOps(Configuration(""), "tenant");

        Assert.Single(services, d => d.ServiceType == typeof(IConnectionMultiplexer));
    }

    [Fact]
    public void A_configured_redis_is_registered_in_any_environment()
    {
        var services = Services(Environments.Production);

        services.AddPlatformOps(Configuration("127.0.0.1:1,abortConnect=false"), "tenant");

        Assert.Contains(services, d => d.ServiceType == typeof(IConnectionMultiplexer));
    }

    private static ServiceCollection Services(string environment)
    {
        var services = new ServiceCollection();
        services.AddSingleton<IHostEnvironment>(new StubEnvironment(environment));
        return services;
    }

    private static IConfiguration Configuration(string? redis) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:Redis"] = redis })
            .Build();

    private sealed class StubEnvironment(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;
        public string ApplicationName { get; set; } = "tests";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
