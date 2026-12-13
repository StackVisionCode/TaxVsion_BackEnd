using System.Text.RegularExpressions;
using Xunit;

namespace TaxVision.BuildingBlocks.Tests.Architecture;

/// <summary>
/// SP-37: <c>IgnoreQueryFilters()</c> salta el filtro de oficina. Los usos de hoy quedan en una línea base por archivo;
/// un uso nuevo tiene que llevar <c>// IgnoreQueryFilters: &lt;motivo&gt;</c> en la misma línea o en una de las 3 anteriores, o la
/// prueba falla. Si un archivo baja su cantidad, se baja también la línea base (trinquete).
/// Para regenerarla: <c>UPDATE_IGNORE_QUERY_FILTERS_BASELINE=1 dotnet test --filter IgnoreQueryFiltersBaselineTests</c>.
/// </summary>
public sealed class IgnoreQueryFiltersBaselineTests
{
    private const string BaselineRelativePath =
        "deploy/tests/TaxVision.BuildingBlocks.Tests/Architecture/IgnoreQueryFiltersBaseline.txt";

    [Fact]
    public void Unjustified_use_is_counted()
    {
        string[] lines = ["var rows = db.Items.IgnoreQueryFilters().ToList();", "var x = 1;"];

        Assert.Equal(1, IgnoreQueryFiltersInventory.CountUnjustified(lines));
    }

    [Fact]
    public void Use_with_reason_on_same_or_previous_line_is_not_counted()
    {
        string[] lines =
        [
            "// IgnoreQueryFilters: job de todas las oficinas",
            "var a = db.Items.IgnoreQueryFilters().ToList();",
            "var b = db.Items.IgnoreQueryFilters().ToList(); // IgnoreQueryFilters: lookup por hash de token",
        ];

        Assert.Equal(0, IgnoreQueryFiltersInventory.CountUnjustified(lines));
    }

    [Fact]
    public void Marker_without_reason_or_mention_in_comment_does_not_count_as_use_or_justification()
    {
        string[] lines =
        [
            "/// Usa <c>IgnoreQueryFilters()</c> con el tenant en el predicado.",
            "// IgnoreQueryFilters:",
            "var a = db.Items.IgnoreQueryFilters().ToList();",
        ];

        Assert.Equal(1, IgnoreQueryFiltersInventory.CountUnjustified(lines));
    }

    [Fact]
    public void New_file_and_higher_count_are_violations_and_lower_count_asks_to_lower_the_baseline()
    {
        var baseline = new Dictionary<string, int> { ["A.cs"] = 2, ["B.cs"] = 3 };
        var actual = new Dictionary<string, int>
        {
            ["A.cs"] = 3,
            ["B.cs"] = 1,
            ["C.cs"] = 1,
        };

        var violations = IgnoreQueryFiltersInventory.Compare(baseline, actual);

        Assert.Contains(violations, v => v.StartsWith("A.cs:", StringComparison.Ordinal) && v.Contains("3 > 2"));
        Assert.Contains(violations, v => v.StartsWith("B.cs:", StringComparison.Ordinal) && v.Contains("bajar"));
        Assert.Contains(violations, v => v.StartsWith("C.cs:", StringComparison.Ordinal) && v.Contains("nuevo"));
        Assert.Equal(3, violations.Count);
    }

    [Fact]
    public void Source_tree_matches_the_baseline()
    {
        var root = RepoRoot();
        var actual = IgnoreQueryFiltersInventory.Scan(Path.Combine(root, "src"));
        var baselinePath = Path.Combine(root, BaselineRelativePath);

        if (Environment.GetEnvironmentVariable("UPDATE_IGNORE_QUERY_FILTERS_BASELINE") == "1")
        {
            IgnoreQueryFiltersInventory.WriteBaseline(baselinePath, actual);
            return;
        }

        Assert.True(File.Exists(baselinePath), $"Falta la línea base {BaselineRelativePath}.");
        var violations = IgnoreQueryFiltersInventory.Compare(
            IgnoreQueryFiltersInventory.ReadBaseline(baselinePath),
            actual
        );

        Assert.True(
            violations.Count == 0,
            "IgnoreQueryFilters() fuera de la línea base (SP-37). Justifica el uso con "
                + "'// IgnoreQueryFilters: <motivo>' o ajusta la línea base:\n"
                + string.Join("\n", violations)
        );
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

/// <summary>Cuenta los <c>IgnoreQueryFilters()</c> sin justificar por archivo y los compara con la línea base.</summary>
internal static partial class IgnoreQueryFiltersInventory
{
    // La justificación vale en la misma línea o en una de las 3 anteriores (la sentencia suele empezar arriba).
    private const int JustificationReach = 3;

    [GeneratedRegex(@"\bIgnoreQueryFilters\s*\(")]
    private static partial Regex Use();

    [GeneratedRegex(@"//\s*IgnoreQueryFilters:\s*\S")]
    private static partial Regex Justification();

    public static int CountUnjustified(IReadOnlyList<string> lines)
    {
        var count = 0;
        for (var i = 0; i < lines.Count; i++)
        {
            var uses = Use().Matches(WithoutComment(lines[i])).Count;
            if (uses == 0)
                continue;

            var justified = Enumerable
                .Range(Math.Max(0, i - JustificationReach), Math.Min(i, JustificationReach) + 1)
                .Any(j => Justification().IsMatch(lines[j]));
            if (!justified)
                count += uses;
        }

        return count;
    }

    public static IReadOnlyList<string> Compare(
        IReadOnlyDictionary<string, int> baseline,
        IReadOnlyDictionary<string, int> actual
    )
    {
        var violations = new List<string>();
        foreach (var (file, count) in actual.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            if (!baseline.TryGetValue(file, out var allowed))
                violations.Add($"{file}: {count} uso(s) nuevo(s) sin justificar.");
            else if (count > allowed)
                violations.Add($"{file}: {count} > {allowed} usos sin justificar.");
        }

        foreach (var (file, allowed) in baseline.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            var count = actual.GetValueOrDefault(file);
            if (count < allowed)
                violations.Add($"{file}: quedan {count} de {allowed}; bajar la línea base.");
        }

        return violations;
    }

    public static Dictionary<string, int> Scan(string srcRoot)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var file in Directory.EnumerateFiles(srcRoot, "*.cs", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(srcRoot, file).Replace('\\', '/');
            if (
                relative.Contains("/bin/", StringComparison.Ordinal)
                || relative.Contains("/obj/", StringComparison.Ordinal)
                || relative.Contains("/Migrations/", StringComparison.Ordinal)
            )
                continue;

            var count = CountUnjustified(File.ReadAllLines(file));
            if (count > 0)
                counts[relative] = count;
        }

        return counts;
    }

    // Formato: "<cantidad>\t<ruta relativa a src/>"; "#" abre un comentario.
    public static Dictionary<string, int> ReadBaseline(string path) =>
        File.ReadLines(path)
            .Where(line => !string.IsNullOrWhiteSpace(line) && !line.StartsWith('#'))
            .Select(line => line.Split('\t'))
            .ToDictionary(parts => parts[1].Trim(), parts => int.Parse(parts[0]), StringComparer.Ordinal);

    public static void WriteBaseline(string path, IReadOnlyDictionary<string, int> counts)
    {
        var lines = new List<string>
        {
            "# SP-37: usos de IgnoreQueryFilters() sin '// IgnoreQueryFilters: <motivo>' por archivo (relativo a src/).",
            "# Solo puede bajar. Regenerar: UPDATE_IGNORE_QUERY_FILTERS_BASELINE=1 dotnet test --filter IgnoreQueryFiltersBaselineTests",
        };
        lines.AddRange(
            counts.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => $"{pair.Value}\t{pair.Key}")
        );
        File.WriteAllText(path, string.Join("\r\n", lines) + "\r\n");
    }

    // Quita el comentario de línea si el "//" no está dentro de un string.
    private static string WithoutComment(string line)
    {
        var inString = false;
        for (var i = 0; i < line.Length - 1; i++)
        {
            if (line[i] == '"' && (i == 0 || line[i - 1] != '\\'))
                inString = !inString;
            else if (!inString && line[i] == '/' && line[i + 1] == '/')
                return line[..i];
        }

        return line;
    }
}
