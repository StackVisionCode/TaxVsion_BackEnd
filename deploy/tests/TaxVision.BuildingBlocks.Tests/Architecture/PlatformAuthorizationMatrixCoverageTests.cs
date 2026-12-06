using System.Text.RegularExpressions;
using Xunit;

namespace TaxVision.BuildingBlocks.Tests.Architecture;

/// <summary>
/// V2-F9-L02: todo servicio con endpoints de plataforma corre la tabla BOLA/BFLA
/// (<c>PlatformAuthorizationMatrixTests</c>, que descubre sus endpoints por reflexión). Un servicio nuevo con
/// endpoints de operador y sin la tabla → rojo. Communication (Node) y el Gateway tienen la suya.
/// </summary>
public sealed partial class PlatformAuthorizationMatrixCoverageTests
{
    [Fact]
    public void Every_service_with_platform_endpoints_runs_the_matrix()
    {
        var root = RepoRoot();
        var services = Path.Combine(root, "src", "Services");
        var missing = new List<string>();

        foreach (var service in Directory.EnumerateDirectories(services).Select(Path.GetFileName))
        {
            var hasPlatformEndpoints = Directory
                .EnumerateFiles(Path.Combine(services, service!), "*Controller.cs", SearchOption.AllDirectories)
                .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
                .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}"))
                .Any(f => PlatformMarker().IsMatch(File.ReadAllText(f)));
            if (!hasPlatformEndpoints)
                continue;

            var tests = Path.Combine(root, "deploy", "tests", $"TaxVision.{service}.Tests");
            var covered =
                Directory.Exists(tests)
                && Directory
                    .EnumerateFiles(tests, "PlatformAuthorizationMatrixTests.cs", SearchOption.AllDirectories)
                    .Any(f => !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"));
            if (!covered)
                missing.Add(service!);
        }

        Assert.True(
            missing.Count == 0,
            "Servicios sin PlatformAuthorizationMatrixTests: " + string.Join(", ", missing)
        );
    }

    [Fact]
    public void Communication_and_the_gateway_run_their_matrix()
    {
        var root = RepoRoot();

        Assert.True(
            File.Exists(
                Path.Combine(
                    root,
                    "src",
                    "Services",
                    "Communication",
                    "tests",
                    "unit",
                    "platform-authorization-matrix.test.ts"
                )
            )
        );
        Assert.Contains(
            "Every_platform_system_route_denies_an_operator_without_its_permission",
            File.ReadAllText(
                Path.Combine(
                    root,
                    "deploy",
                    "tests",
                    "TaxVision.Gateway.Tests",
                    "PlatformSystem",
                    "PlatformSystemEndpointsTests.cs"
                )
            )
        );
    }

    // Solo operador en [AllowActorTypes], o un permiso de plataforma (también el de HasPermissionForActor).
    [GeneratedRegex(
        @"AllowActorTypes\(ActorType\.PlatformAdmin(, ActorType\.Service)?\)|AllowActorTypes\(ActorType\.Service, ActorType\.PlatformAdmin\)|HasPermission\(PlatformPermissions\.|HasPermissionForActor\(ActorType\.PlatformAdmin"
    )]
    private static partial Regex PlatformMarker();

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "TaxVision.slnx")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Could not locate the repo root (TaxVision.slnx).");
    }
}
