using System.Text.Json;

namespace TaxVision.Auth.Tests.Deploy;

public sealed class PlatformAttestationDeployWiringTests
{
    // Encendida por defecto: sin versión publicada no exige nada; al publicar, cada operador firma al entrar.
    [Fact]
    public void Operator_notice_signature_is_on_by_default_and_not_turned_off_by_the_compose()
    {
        using var appsettings = JsonDocument.Parse(
            ReadRepoFile("src/Services/Auth/Api/appsettings.json"),
            new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }
        );

        Assert.True(appsettings.RootElement.GetProperty("PlatformAttestation").GetProperty("Enabled").GetBoolean());
        Assert.DoesNotContain("PlatformAttestation__Enabled", ReadRepoFile("deploy/docker/docker-compose.yml"));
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
