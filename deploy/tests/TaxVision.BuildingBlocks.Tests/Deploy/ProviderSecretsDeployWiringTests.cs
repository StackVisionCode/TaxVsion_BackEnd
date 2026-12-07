using System.Text.RegularExpressions;
using Xunit;

namespace TaxVision.BuildingBlocks.Tests.Deploy;

/// <summary>
/// Las credenciales de los proveedores de pago y SMS se cifran con su propia llave, solo en payment-app-api y sms-api.
/// Es opcional en compose: sin ella los dos servicios arrancan y siguen con las variables de entorno.
/// </summary>
public sealed class ProviderSecretsDeployWiringTests
{
    private const string Key = "PROVIDER_SECRETS_MASTER_KEY";

    [Theory]
    [InlineData("payment-app-api")]
    [InlineData("sms-api")]
    public void The_service_receives_the_provider_secrets_key_and_the_platform_settings(string service)
    {
        var block = ServiceBlock(ReadRepoFile("deploy/docker/docker-compose.yml"), service);

        Assert.Matches($@"Encryption__MasterKey:\s*\$\{{{Key}:-\}}", block);
        Assert.Single(Regex.Matches(block, "Encryption__MasterKey:"));
        Assert.Contains("<<: *platform-settings-env", block);
    }

    [Fact]
    public void Only_those_two_services_receive_the_key_and_the_deploy_job_writes_it()
    {
        Assert.Equal(2, Regex.Matches(ReadRepoFile("deploy/docker/docker-compose.yml"), $@"\$\{{{Key}").Count);

        var workflow = ReadRepoFile(".github/workflows/deploy.yml");
        var line = workflow.IndexOf($"{Key}=${{{{ secrets.{Key} }}}}", StringComparison.Ordinal);
        Assert.True(line > workflow.IndexOf("environment: production-extra", StringComparison.Ordinal));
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
