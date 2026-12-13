using System.Text.RegularExpressions;
using Xunit;

namespace TaxVision.BuildingBlocks.Tests.Deploy;

/// <summary>
/// SP-37: las migraciones no corren al arrancar los servicios; las aplica el job aparte <c>migrations</c> antes del
/// <c>up -d</c>. Si una falla, el script corta (<c>set -eu</c>) y el paso del deploy falla sin levantar nada. Un
/// solo deploy a la vez (<c>concurrency</c>) y el candado de migraciones de EF Core evitan dos migraciones juntas.
/// </summary>
public sealed class MigrationsDeployWiringTests
{
    private static readonly Regex StartupMigration = new(
        @"\.(?:Migrate|MigrateAsync|EnsureCreated|EnsureCreatedAsync)\s*\(",
        RegexOptions.Compiled
    );

    [Fact]
    public void No_service_applies_migrations_at_startup()
    {
        var src = Path.Combine(RepoRoot(), "src");
        var offenders = Directory
            .EnumerateFiles(src, "*.cs", SearchOption.AllDirectories)
            .Select(file => (file, relative: Path.GetRelativePath(src, file).Replace('\\', '/')))
            .Where(f =>
                !f.relative.Contains("/bin/", StringComparison.Ordinal)
                && !f.relative.Contains("/obj/", StringComparison.Ordinal)
                && !f.relative.Contains("/Migrations/", StringComparison.Ordinal)
            )
            .Where(f => File.ReadLines(f.file).Any(line => StartupMigration.IsMatch(line)))
            .Select(f => f.relative)
            .ToList();

        Assert.True(offenders.Count == 0, "Migración al arrancar:\n" + string.Join("\n", offenders));
    }

    [Fact]
    public void Migration_script_stops_on_the_first_failure()
    {
        var script = File.ReadAllLines(Path.Combine(RepoRoot(), "deploy/docker/migrations/apply-migrations.sh"));

        Assert.Contains(script, line => line.Trim() == "set -eu");
    }

    [Fact]
    public void Deploy_applies_migrations_before_starting_services_and_one_deploy_at_a_time()
    {
        var workflow = File.ReadAllText(Path.Combine(RepoRoot(), ".github/workflows/deploy.yml"));

        var migrate = workflow.IndexOf("run --rm migrations", StringComparison.Ordinal);
        var up = workflow.IndexOf("up -d --remove-orphans", StringComparison.Ordinal);
        Assert.True(migrate > 0 && up > migrate, "El deploy tiene que migrar antes del up -d.");
        Assert.Matches(new Regex(@"(?m)^concurrency:\s*\r?\n\s+group:\s*production-deploy"), workflow);
        Assert.Contains("cancel-in-progress: false", workflow, StringComparison.Ordinal);
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "TaxVision.slnx")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        return dir!.FullName;
    }
}
