using System.Text.RegularExpressions;
using Xunit;

namespace TaxVision.BuildingBlocks.Tests.Architecture;

/// <summary>
/// El <c>message</c> de un <c>Error</c> es la fuente inglesa del catálogo de errores de los fronts (i18n): el
/// español lo pone el front por código. Recorre <c>src/</c> y falla ante un mensaje con acentos o con palabras
/// frecuentes del español. Lee <c>new Error(code, message)</c> en todo el código y el <c>new(code, message)</c>
/// tipado por destino de los archivos <c>*Errors.cs</c>.
/// </summary>
public sealed class ErrorSourceLanguageArchitectureTests
{
    private const string Literal = "\\$?@?\"(?<{0}>(?:[^\"\\\\\\r\\n]|\\\\.)*)\"";

    private static readonly Regex NewError = new(
        "\\bnew\\s+Error\\s*\\(\\s*" + string.Format(Literal, "code") + "\\s*,\\s*" + string.Format(Literal, "msg"),
        RegexOptions.Compiled
    );

    private static readonly Regex TargetTyped = new(
        "\\bnew\\s*\\(\\s*" + string.Format(Literal, "code") + "\\s*,\\s*" + string.Format(Literal, "msg"),
        RegexOptions.Compiled
    );

    private static readonly Regex Spanish = new(
        "[áéíóúñ¿¡]|\\b(?:no se|debe|deben|requerid[oa]|obligatori[oa]|inv[aá]lid[oa]|no encontrad[oa]|no existe"
            + "|ya existe|no puede|no tiene|no hay|para el|para la|saldo|monedero|intent[aá]|contrase[nñ]a|correo"
            + "|archivo|carpeta|fecha|nota|adjunto|moneda|monto|cobro|canal|tarifa|vigente|excede|congelado)\\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled
    );

    // Código → motivo. Un mensaje que a propósito no es inglés necesita justificación escrita.
    private static readonly Dictionary<string, string> Exceptions = new();

    [Fact]
    public void Every_error_message_in_the_backend_is_english()
    {
        var src = Path.Combine(RepoRoot(), "src");
        var offenders = new List<string>();
        var seen = new HashSet<string>();

        foreach (var file in Directory.EnumerateFiles(src, "*.cs", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(src, file).Replace('\\', '/');
            if (IsGenerated(relative))
                continue;

            var text = File.ReadAllText(file);
            var matches = NewError.Matches(text).AsEnumerable();
            if (relative.EndsWith("Errors.cs", StringComparison.Ordinal))
                matches = matches.Concat(TargetTyped.Matches(text));

            foreach (var match in matches)
            {
                var code = match.Groups["code"].Value;
                var message = match.Groups["msg"].Value;
                seen.Add(code);
                if (Spanish.IsMatch(message) && !Exceptions.ContainsKey(code))
                    offenders.Add($"{relative}: {code} → \"{message}\"");
            }
        }

        Assert.True(seen.Count > 1000, $"La búsqueda solo vio {seen.Count} códigos: revisa las expresiones.");
        Assert.True(
            offenders.Count == 0,
            "Mensajes de error que no están en inglés (el español va en el catálogo del front):\n"
                + string.Join("\n", offenders.Distinct())
        );
        Assert.All(Exceptions.Keys, code => Assert.Contains(code, seen));
    }

    private static bool IsGenerated(string relative) =>
        relative.Contains("/Migrations/", StringComparison.Ordinal)
        || relative.Contains("/bin/", StringComparison.Ordinal)
        || relative.Contains("/obj/", StringComparison.Ordinal)
        || relative.Contains("/Internal/Generated/", StringComparison.Ordinal);

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "TaxVision.slnx")))
            dir = dir.Parent;

        Assert.NotNull(dir);
        return dir!.FullName;
    }
}
