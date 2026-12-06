using System.Text.Json;
using Xunit;

namespace TaxVision.BuildingBlocks.Tests.Architecture;

/// <summary>
/// Orden del dueño: el «pasa todo» de PlatformAdmin nace en Enforce. Si Redis no tiene el modo, cada servicio cae al
/// valor de su appsettings, así que todo servicio con <c>AddActorTypeAuthorization</c> declara Enforce.
/// </summary>
public sealed class PlatformBypassDefaultModeFitnessTests
{
    [Fact]
    public void Every_service_falls_back_to_enforce()
    {
        var root = RepoRoot();
        var programs = Directory
            .EnumerateFiles(Path.Combine(root, "src", "Services"), "Program.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}"))
            .Where(f => File.ReadAllText(f).Contains("AddActorTypeAuthorization", StringComparison.Ordinal))
            .ToList();
        Assert.NotEmpty(programs);

        var missing = new List<string>();
        foreach (var program in programs)
        {
            var settings = Path.Combine(Path.GetDirectoryName(program)!, "appsettings.json");
            using var document = JsonDocument.Parse(
                File.ReadAllText(settings),
                new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }
            );
            var mode =
                document.RootElement.TryGetProperty("Authorization", out var authorization)
                && authorization.TryGetProperty("PlatformBypass", out var bypass)
                && bypass.TryGetProperty("DefaultMode", out var value)
                    ? value.GetString()
                    : null;
            if (mode != "Enforce")
                missing.Add(Path.GetRelativePath(root, settings));
        }

        Assert.True(
            missing.Count == 0,
            "Sin Authorization:PlatformBypass:DefaultMode=Enforce: " + string.Join(" · ", missing)
        );
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "TaxVision.slnx")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Repo root (TaxVision.slnx) not found.");
    }
}
