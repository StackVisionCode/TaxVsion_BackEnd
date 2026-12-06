using System.Text.RegularExpressions;
using Xunit;

namespace TaxVision.BuildingBlocks.Tests.Deploy;

/// <summary>
/// El Gateway pide a Auth los permisos del operador y el estado de los servicios (`/platform/system`) con su
/// cliente M2M `gateway`. Sin el cliente en Auth y sin su secreto en el Gateway, todo `/platform/system`
/// responde 503 ("Permissions can't be verified") en producción. Pasó tras el primer deploy de la consola.
/// </summary>
public sealed class GatewayServiceClientDeployWiringTests
{
    [Fact]
    public void Auth_registers_the_gateway_service_client_with_its_secret()
    {
        var compose = ReadRepoFile("deploy/docker/docker-compose.yml");

        var client = Regex.Match(
            compose,
            @"ServiceAuth__Clients__(?<index>\d+)__ClientId:\s*\$\{GATEWAY_SERVICE_CLIENT_ID:-gateway\}"
        );

        Assert.True(client.Success, "auth-api no registra el cliente M2M `gateway`.");
        var index = client.Groups["index"].Value;
        Assert.Matches($@"ServiceAuth__Clients__{index}__Secret:\s*\$\{{GATEWAY_SERVICE_CLIENT_SECRET[:}}]", compose);
        Assert.Single(Regex.Matches(compose, $@"ServiceAuth__Clients__{index}__ClientId:"));
    }

    [Fact]
    public void The_gateway_receives_the_same_client_and_secret()
    {
        var compose = ReadRepoFile("deploy/docker/docker-compose.yml");

        Assert.Matches(@"Gateway__PlatformSystem__ClientId:\s*\$\{GATEWAY_SERVICE_CLIENT_ID:-gateway\}", compose);
        Assert.Matches(@"Gateway__PlatformSystem__ClientSecret:\s*\$\{GATEWAY_SERVICE_CLIENT_SECRET[:}]", compose);
    }

    // Las corridas de jobs se leen de Redis: sin la cadena, el Gateway busca localhost y Jobs no carga.
    [Fact]
    public void The_gateway_reads_job_runs_from_the_shared_redis()
    {
        var gateway = ServiceBlock(ReadRepoFile("deploy/docker/docker-compose.yml"), "gateway");

        Assert.Matches(@"ConnectionStrings__Redis:\s*redis:6379,password=\$\{REDIS_PASSWORD:\?", gateway);
        Assert.Matches(@"depends_on:(\s*-\s*[\w-]+)*\s*-\s*redis\s", gateway);
    }

    private static string ServiceBlock(string compose, string service)
    {
        var start = Regex.Match(compose, $@"^  {service}:\s*$", RegexOptions.Multiline);
        Assert.True(start.Success, $"No existe el servicio `{service}` en compose.");
        var next = Regex.Match(compose[(start.Index + start.Length)..], @"^  [\w-]+:\s*$", RegexOptions.Multiline);
        return next.Success ? compose.Substring(start.Index, start.Length + next.Index) : compose[start.Index..];
    }

    private static string ReadRepoFile(string relativePath)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, relativePath.Replace('/', Path.DirectorySeparatorChar));
            if (File.Exists(candidate))
                return File.ReadAllText(candidate);
            dir = dir.Parent;
        }

        throw new FileNotFoundException(relativePath);
    }
}
