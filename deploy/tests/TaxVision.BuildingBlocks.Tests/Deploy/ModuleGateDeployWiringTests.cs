using System.Text.RegularExpressions;
using BuildingBlocks.Authorization;
using Xunit;

namespace TaxVision.BuildingBlocks.Tests.Deploy;

/// <summary>
/// A6 — el gate de módulo se sube escalón por escalón mediante configuración, y el plan cuenta con eso
/// como mecanismo de rollback ("<c>Enforce=false</c> por servicio, sin redespliegue de código"). Eso solo
/// es cierto si el flag está cableado en los DOS lados del control plane de producción: referenciado en
/// <c>docker-compose.yml</c> como <c>${VAR:-false}</c> y escrito por <c>deploy.yml</c> desde el secret
/// homónimo. Si falta cualquiera de los dos, poner el secret en "true" no tiene ningún efecto — y lo
/// que se cree encendido sigue en log-only. Mismo contrato que
/// <see cref="AssignmentVisibilityDeployWiringTests"/>.
/// </summary>
public sealed class ModuleGateDeployWiringTests
{
    /// <summary>Un flag por servicio con gate: 15 .NET + Communication (Node). FinancialInsights va en "true" literal.</summary>
    private static readonly string[] ModuleGateEnvVars =
    [
        "CAMPAIGNS_MODULE_GATE_ENFORCE",
        "CONNECTORS_MODULE_GATE_ENFORCE",
        "CORRESPONDENCE_MODULE_GATE_ENFORCE",
        "POSTMASTER_MODULE_GATE_ENFORCE",
        "COMMUNICATION_MODULE_GATE_ENFORCE",
        "CUSTOMER_MODULE_GATE_ENFORCE",
        "SIGNATURE_MODULE_GATE_ENFORCE",
        "CLOUDSTORAGE_MODULE_GATE_ENFORCE",
        "DOCUMENTS_MODULE_GATE_ENFORCE",
        "SCRIBE_MODULE_GATE_ENFORCE",
        "CALENDAR_MODULE_GATE_ENFORCE",
        "NOTES_MODULE_GATE_ENFORCE",
        "REMINDER_MODULE_GATE_ENFORCE",
        "TASKS_MODULE_GATE_ENFORCE",
        "WALLET_MODULE_GATE_ENFORCE",
        "MOBILE_MODULE_GATE_ENFORCE",
    ];

    [Theory]
    [MemberData(nameof(ModuleGateVars))]
    public void Module_gate_flag_is_mapped_in_compose(string varName)
    {
        var compose = ReadRepoFile("deploy/docker/docker-compose.yml");

        Assert.Matches(new Regex(@"\$\{" + Regex.Escape(varName) + @"[:}]"), compose);
    }

    [Theory]
    [MemberData(nameof(ModuleGateVars))]
    public void Module_gate_flag_defaults_to_true_in_compose(string varName)
    {
        var compose = ReadRepoFile("deploy/docker/docker-compose.yml");

        // D-47: el candado bloquea por defecto; el secreto en "false" lo deja solo en registro (rollback).
        Assert.Contains("${" + varName + ":-true}", compose);
    }

    [Fact]
    public void Every_service_that_registers_the_gate_blocks_by_default()
    {
        // SP-24 (D-85): la lista sale del código, no de una tabla a mano. Un servicio nuevo que llame a
        // AddModuleGate y quede en solo registro en el compose hace fallar esta prueba.
        var compose = ReadRepoFile("deploy/docker/docker-compose.yml");
        var services = GatedServiceFolders();

        Assert.True(services.Count >= 16, $"Solo se encontraron {services.Count} servicios con AddModuleGate.");

        var offenders = new List<string>();
        foreach (var folder in services)
        {
            var block = ComposeServiceBlock(compose, folder);
            if (block is null)
            {
                offenders.Add($"{folder} (sin servicio en el compose)");
                continue;
            }
            var enforce = Regex.Match(block, @"(?m)^      Authorization__ModuleGate__Enforce:\s*(?<value>.+)$");
            var value = enforce.Groups["value"].Value.Trim();
            var blocks = value == "\"true\"" || Regex.IsMatch(value, @"^\$\{[A-Z_]+_MODULE_GATE_ENFORCE:-true\}$");
            if (!blocks)
                offenders.Add($"{folder} ({(enforce.Success ? value : "sin Enforce")})");
        }

        Assert.True(
            offenders.Count == 0,
            "Estos servicios registran el candado de módulo pero en el compose quedan en solo registro: "
                + string.Join(", ", offenders)
        );
    }

    [Theory]
    [MemberData(nameof(ModuleGateVars))]
    public void Module_gate_flag_is_passed_by_deploy_workflow(string varName)
    {
        var workflow = ReadRepoFile(".github/workflows/deploy.yml");

        Assert.Contains($"{varName}=${{{{ secrets.{varName} }}}}", workflow);
    }

    [Fact]
    public void The_staged_module_list_is_never_a_variable()
    {
        // El grado de libertad tiene que ser SOLO el booleano. `Enforce: true` con la lista vacía hace
        // que el gate aplique TODOS los módulos de golpe, así que una lista tomada de un secret (que
        // puede llegar vacío) saltaría el escalón completo sin que nadie lo note. Por eso en el compose
        // la lista va literal, servicio por servicio.
        var compose = ReadRepoFile("deploy/docker/docker-compose.yml");

        var interpolated = Regex
            .Matches(
                compose,
                @"(Authorization__ModuleGate__EnforcedModules__\d+|COMMUNICATION_MODULE_GATE_ENFORCED_MODULES):\s*(?<value>.+)"
            )
            .Select(match => match.Groups["value"].Value.Trim())
            .Where(value => value.Contains('$', StringComparison.Ordinal))
            .ToList();

        Assert.True(
            interpolated.Count == 0,
            "EnforcedModules debe ser literal en el compose, no una variable: " + string.Join(", ", interpolated)
        );
    }

    [Fact]
    public void Every_service_with_the_gate_lists_at_least_one_module()
    {
        // Un servicio con `Enforce` cableado pero sin lista aplicaría TODOS los módulos en cuanto se
        // encendiera su secret — el estado final, no un escalón.
        var compose = ReadRepoFile("deploy/docker/docker-compose.yml");

        // Node tiene su propio par de variables (emite permisos de `comms` y de `meetings`), con la
        // lista igual de literal y por el mismo motivo.
        Assert.Contains("COMMUNICATION_MODULE_GATE_ENFORCED_MODULES:", compose, StringComparison.Ordinal);

        var enforceCount = Regex.Matches(compose, @"Authorization__ModuleGate__Enforce:").Count;
        var moduleCount = Regex.Matches(compose, @"Authorization__ModuleGate__EnforcedModules__\d+:").Count;

        // 16 desde Mobile (mobile-api, módulo mileage, 2026-11-19).
        Assert.Equal(16, enforceCount);
        Assert.True(
            moduleCount >= enforceCount,
            $"Hay {enforceCount} servicios con Enforce y solo {moduleCount} entradas de módulo."
        );
    }

    [Fact]
    public void Every_module_the_gate_knows_is_enforced_by_some_service()
    {
        // 🔴 El fallo que este test existe para atrapar: se separó `meetings` de `comms`, se metió en
        // los planes y se puso a la venta a 29 USD… y no quedó en la lista de NINGÚN servicio, así que
        // el gate nunca lo habría aplicado. Un módulo que se cobra y no se hace cumplir es peor que no
        // tenerlo: el tenant paga por algo que ya podía usar.
        //
        // Estos modulos no tienen endpoints y no se venden.
        string[] withoutEndpoints = ["marketing", "builder", "irs", "miles"];

        var compose = ReadRepoFile("deploy/docker/docker-compose.yml");
        var enforcedSomewhere = Regex
            .Matches(
                compose,
                @"(?:Authorization__ModuleGate__EnforcedModules__\d+|COMMUNICATION_MODULE_GATE_ENFORCED_MODULES):\s*(?<value>[^
#]+)"
            )
            .SelectMany(match => match.Groups["value"].Value.Split(','))
            .Select(module => module.Trim())
            .Where(module => module.Length > 0)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var orphans = PermissionModuleMap
            .KnownModules.Where(module => !withoutEndpoints.Contains(module, StringComparer.OrdinalIgnoreCase))
            .Where(module => !enforcedSomewhere.Contains(module))
            .Order(StringComparer.Ordinal)
            .ToList();

        Assert.True(
            orphans.Count == 0,
            "Estos módulos existen en el mapa y se venden, pero ningún servicio los aplicaría: "
                + string.Join(", ", orphans)
        );
    }

    public static IEnumerable<object[]> ModuleGateVars() => ModuleGateEnvVars.Select(v => new object[] { v });

    /// <summary>Carpetas de src/Services cuyo Program.cs registra el candado (AddModuleGate).</summary>
    private static List<string> GatedServiceFolders()
    {
        var services = Path.Combine(RepoRoot(), "src", "Services");
        return Directory
            .EnumerateFiles(services, "Program.cs", SearchOption.AllDirectories)
            .Where(path => path.Contains(".Api" + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            .Where(path => !path.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar))
            .Where(path => File.ReadAllText(path).Contains("AddModuleGate(", StringComparison.Ordinal))
            .Select(path => Path.GetRelativePath(services, path).Split(Path.DirectorySeparatorChar)[0])
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>Bloque del servicio "&lt;carpeta&gt;-api" del compose, sin guiones al comparar (FinancialInsights).</summary>
    private static string? ComposeServiceBlock(string compose, string folder)
    {
        var lines = compose.Replace("\r\n", "\n").Split('\n');
        var wanted = folder.ToLowerInvariant() + "api";
        var start = Array.FindIndex(
            lines,
            line =>
            {
                var match = Regex.Match(line, @"^  (?<name>[a-z0-9-]+):\s*$");
                return match.Success && match.Groups["name"].Value.Replace("-", "") == wanted;
            }
        );
        if (start < 0)
            return null;
        var block = lines.Skip(start + 1).TakeWhile(line => !Regex.IsMatch(line, @"^ {0,2}[a-z0-9-]+:\s*$"));
        return string.Join('\n', block);
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "TaxVision.slnx")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new DirectoryNotFoundException("TaxVision.slnx");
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

        throw new FileNotFoundException(
            $"Could not locate '{relativePath}' walking up from {AppContext.BaseDirectory}."
        );
    }
}
