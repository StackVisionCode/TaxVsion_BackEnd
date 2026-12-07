using System.Text.Json;
using System.Text.RegularExpressions;
using Xunit;

namespace TaxVision.BuildingBlocks.Tests.Deploy;

/// <summary>
/// Las imágenes copian <c>global.json</c> y compilan con su propio SDK: si las versiones no coinciden, el despliegue
/// falla en <c>dotnet restore</c>.
/// </summary>
public sealed class DotnetSdkImageVersionTests
{
    [Fact]
    public void Every_dockerfile_uses_the_sdk_pinned_in_global_json()
    {
        var root = RepoRoot();
        using var globalJson = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "global.json")));
        var pinned = globalJson.RootElement.GetProperty("sdk").GetProperty("version").GetString();

        var images = new[] { "src", "deploy" }
            .SelectMany(folder =>
                Directory.EnumerateFiles(
                    Path.Combine(root, folder),
                    "Dockerfile",
                    new EnumerationOptions { RecurseSubdirectories = true }
                )
            )
            .Where(path => !path.Contains("node_modules"))
            .SelectMany(path =>
                Regex
                    .Matches(File.ReadAllText(path), @"dotnet/sdk:(\S+)")
                    .Select(match => (Path: Path.GetRelativePath(root, path), Version: match.Groups[1].Value))
            )
            .ToList();

        Assert.NotEmpty(images);
        Assert.DoesNotContain(images, image => image.Version != pinned);
    }

    private static string RepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "global.json")))
                return dir.FullName;
        }

        throw new DirectoryNotFoundException("global.json was not found above the test folder.");
    }
}
