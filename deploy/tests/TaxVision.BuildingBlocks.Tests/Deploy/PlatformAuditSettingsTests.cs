using System.Text.Json;
using Xunit;

namespace TaxVision.BuildingBlocks.Tests.Deploy;

/// <summary>PC-12 y PC-03: ningún servicio sale sin auditoría de operadores ni sin exigir ticket en producción.</summary>
public sealed class PlatformAuditSettingsTests
{
    [Fact]
    public void Every_api_enables_the_operator_audit()
    {
        var services = Path.Combine(RepositoryRoot(), "src", "Services");
        var offenders = Directory
            .EnumerateFiles(services, "Program.cs", SearchOption.AllDirectories)
            .Where(path => path.EndsWith($"Api{Path.DirectorySeparatorChar}Program.cs", StringComparison.Ordinal))
            .Select(path => Path.Combine(Path.GetDirectoryName(path)!, "appsettings.json"))
            .Where(path => !IsAuditEnabled(path))
            .Select(path => Path.GetRelativePath(services, path))
            .ToList();

        Assert.Empty(offenders);
    }

    [Fact]
    public void Every_api_requires_a_ticket_in_production()
    {
        var offenders = new List<string>();
        foreach (var (service, block) in ComposeServices())
        {
            if (
                service.EndsWith("-api", StringComparison.Ordinal)
                && block.Contains("ASPNETCORE_ENVIRONMENT:", StringComparison.Ordinal)
                && !block.Contains("PlatformAudit__RequireTicketForOfficeActions: \"true\"", StringComparison.Ordinal)
            )
                offenders.Add(service);
        }

        Assert.Empty(offenders);
    }

    private static bool IsAuditEnabled(string path)
    {
        if (!File.Exists(path))
            return false;

        var options = new JsonDocumentOptions
        {
            CommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
        };
        using var json = JsonDocument.Parse(File.ReadAllText(path), options);
        return json.RootElement.TryGetProperty("PlatformAudit", out var section)
            && section.TryGetProperty("Enabled", out var enabled)
            && enabled.ValueKind == JsonValueKind.True;
    }

    private static IEnumerable<(string Service, string Block)> ComposeServices()
    {
        var compose = File.ReadAllLines(Path.Combine(RepositoryRoot(), "deploy", "docker", "docker-compose.yml"));
        string? service = null;
        var block = new List<string>();
        foreach (var line in compose)
        {
            var isHeader = line.Length > 3 && line.StartsWith("  ", StringComparison.Ordinal) && line[2] != ' ';
            if (isHeader && line.TrimEnd().EndsWith(':'))
            {
                if (service is not null)
                    yield return (service, string.Join('\n', block));
                service = line.Trim().TrimEnd(':');
                block.Clear();
            }
            else
            {
                block.Add(line);
            }
        }

        if (service is not null)
            yield return (service, string.Join('\n', block));
    }

    private static string RepositoryRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "TaxVision.slnx")))
                return dir.FullName;
        throw new InvalidOperationException("No se encontró TaxVision.slnx.");
    }
}
