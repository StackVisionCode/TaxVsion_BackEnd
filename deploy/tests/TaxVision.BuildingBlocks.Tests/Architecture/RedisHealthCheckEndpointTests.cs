using System.Text.RegularExpressions;
using BuildingBlocks.Web.Health;
using Xunit;

namespace TaxVision.BuildingBlocks.Tests.Architecture;

/// <summary>
/// La cadena de Redis lleva opciones (`redis:6379,password=…`). Partirla a mano con `Split(':')` deja
/// `6379,password=…` como puerto y el servicio no arranca. Todo health check de Redis usa <see cref="HostPort"/>.
/// </summary>
public sealed class RedisHealthCheckEndpointTests
{
    private static readonly Regex HandSplitRedis = new(
        @"GetConnectionString\(""Redis""\)[^;]*\.Split\(':'\)",
        RegexOptions.Singleline | RegexOptions.Compiled
    );

    [Fact]
    public void HostPort_ignores_the_options_after_the_endpoint()
    {
        var endpoint = HostPort.Parse("redis:6379,password=abc123,abortConnect=false", 6379);

        Assert.Equal(new HostPort("redis", 6379), endpoint);
    }

    [Fact]
    public void No_program_splits_the_redis_connection_string_by_hand()
    {
        var root = RepositoryRoot();
        var offenders = Directory
            .EnumerateFiles(Path.Combine(root, "src"), "Program.cs", SearchOption.AllDirectories)
            .Where(file => !file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}"))
            .Where(file => HandSplitRedis.IsMatch(File.ReadAllText(file)))
            .Select(file => Path.GetRelativePath(root, file))
            .ToList();

        Assert.True(
            offenders.Count == 0,
            "Health check de Redis partido a mano (se cae con `,password=`); usar HostPort.Parse:\n  "
                + string.Join("\n  ", offenders)
        );
    }

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "TaxVision.slnx")))
            directory = directory.Parent;
        return directory?.FullName ?? throw new InvalidOperationException("TaxVision.slnx not found.");
    }
}
