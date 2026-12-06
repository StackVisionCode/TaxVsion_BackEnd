using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using TaxVision.Connectors.Tests.Architecture;

namespace TaxVision.Connectors.Tests.Deploy;

/// <summary>
/// Connectors no arranca sin Redis (locks, rate limit, estado OAuth, corridas de jobs). appsettings no trae una
/// cadena vacía que lo disimule y, si el entorno no la define, el arranque falla con un mensaje claro.
/// </summary>
public sealed class ConnectorsRedisConfigurationTests
{
    [Fact]
    public void Appsettings_does_not_ship_an_empty_redis_connection()
    {
        using var json = JsonDocument.Parse(
            File.ReadAllText(
                Path.Combine(
                    RepoRoot(),
                    "src",
                    "Services",
                    "Connectors",
                    "TaxVision.Connectors.Api",
                    "appsettings.json"
                )
            )
        );

        var hasEmptyRedis =
            json.RootElement.TryGetProperty("ConnectionStrings", out var connections)
            && connections.TryGetProperty("Redis", out var redis)
            && string.IsNullOrWhiteSpace(redis.GetString());
        Assert.False(hasEmptyRedis);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Startup_without_redis_fails_with_a_clear_message(string redis)
    {
        using var factory = new ConnectorsRoutingHostFactory().WithWebHostBuilder(builder =>
            builder.UseSetting("ConnectionStrings:Redis", redis)
        );

        var error = Assert.ThrowsAny<Exception>(() => factory.Services);

        var message = Innermost(error).Message;
        Assert.Contains("ConnectionStrings:Redis", message, StringComparison.Ordinal);
        Assert.Contains("ConnectionStrings__Redis", message, StringComparison.Ordinal);
    }

    private static Exception Innermost(Exception error)
    {
        while (error.InnerException is not null)
            error = error.InnerException;
        return error;
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "TaxVision.slnx")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Repo root not found.");
    }
}
