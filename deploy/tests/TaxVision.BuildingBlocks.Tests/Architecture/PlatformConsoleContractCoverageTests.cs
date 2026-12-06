using System.Text.Json;
using Xunit;

namespace TaxVision.BuildingBlocks.Tests.Architecture;

/// <summary>
/// Todo servicio que la consola de plataforma llama (según su manifiesto <c>platform-api.contract.json</c>) verifica
/// ese contrato: <c>PlatformConsoleContractTests</c> en su proyecto de pruebas; el Gateway en
/// <c>TaxVision.Gateway.Tests</c> y Communication (Node) en <c>tests/unit/platform-console-contract.test.ts</c>.
/// Un servicio nuevo en la consola sin su prueba → rojo. Sin el repo de la consola, se salta.
/// </summary>
public sealed class PlatformConsoleContractCoverageTests
{
    [ConsoleManifestFact]
    public void Every_service_the_console_calls_verifies_the_contract()
    {
        var root = RepoRoot();
        var path = ManifestPath()!;
        Assert.True(File.Exists(path), $"TAXOFFIX_CONSOLE_CONTRACT apunta a un archivo que no existe: {path}");
        using var manifest = JsonDocument.Parse(File.ReadAllText(path));
        var services = manifest
            .RootElement.GetProperty("endpoints")
            .EnumerateArray()
            .Select(e => e.GetProperty("service").GetString()!)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToList();
        Assert.NotEmpty(services);

        var missing = services.Where(service => !Covered(root, service)).ToList();

        Assert.True(
            missing.Count == 0,
            "Servicios que la consola llama sin prueba de contrato: " + string.Join(", ", missing)
        );
    }

    private static bool Covered(string root, string service)
    {
        if (service == "Communication")
            return File.Exists(
                Path.Combine(
                    root,
                    "src",
                    "Services",
                    "Communication",
                    "tests",
                    "unit",
                    "platform-console-contract.test.ts"
                )
            );
        var tests = Path.Combine(root, "deploy", "tests", $"TaxVision.{service}.Tests");
        return Directory.Exists(tests)
            && Directory
                .EnumerateFiles(tests, "PlatformConsoleContractTests.cs", SearchOption.AllDirectories)
                .Any(f => !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"));
    }

    internal static string? ManifestPath()
    {
        var configured = Environment.GetEnvironmentVariable("TAXOFFIX_CONSOLE_CONTRACT");
        if (!string.IsNullOrWhiteSpace(configured))
            return configured;
        var root = new DirectoryInfo(RepoRoot());
        var path = Path.Combine(
            root.Parent?.FullName ?? root.FullName,
            "TaxOffix_PlatformConsole",
            "contracts",
            "platform-api.contract.json"
        );
        return File.Exists(path) ? path : null;
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "TaxVision.slnx")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Could not locate the repo root (TaxVision.slnx).");
    }

    /// <summary>Se salta si no está el manifiesto de la consola.</summary>
    private sealed class ConsoleManifestFactAttribute : FactAttribute
    {
        public ConsoleManifestFactAttribute()
        {
            if (ManifestPath() is null)
                Skip =
                    "No está el manifiesto de la consola: clona TaxOffix_PlatformConsole junto al backend o define "
                    + "TAXOFFIX_CONSOLE_CONTRACT.";
        }
    }
}
