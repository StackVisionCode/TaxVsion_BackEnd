using Xunit;

namespace TaxVision.BuildingBlocks.Tests.Architecture;

/// <summary>
/// Dos peticiones a la vez del mismo usuario pueden crear la misma fila de permisos. El contexto avisa con
/// <c>ConflictException</c>: si el escritor no la atrapa, la persona recibe un 409 por algo que ya está guardado.
/// </summary>
public sealed class PermissionsProjectionRaceFitnessTests
{
    [Fact]
    public void Every_projection_writer_tolerates_a_concurrent_insert()
    {
        var writers = Directory
            .GetFiles(
                Path.Combine(RepoRoot(), "src", "Services"),
                "PermissionsProjectionWriter.cs",
                SearchOption.AllDirectories
            )
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}"))
            .ToList();

        var broken = writers
            .Where(path => !Catches(File.ReadAllText(path)))
            .Select(path => Path.GetRelativePath(RepoRoot(), path))
            .ToList();

        Assert.True(writers.Count >= 15, "No se encontraron los escritores de permisos.");
        Assert.True(broken.Count == 0, "No atrapan ConflictException:\n" + string.Join("\n", broken));
    }

    private static bool Catches(string source) =>
        source.Contains("catch (ConflictException", StringComparison.Ordinal)
        || source.Contains("when (ex is ConflictException", StringComparison.Ordinal);

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "TaxVision.slnx")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        return dir!.FullName;
    }
}
