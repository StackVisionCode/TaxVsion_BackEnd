using System.Text;
using System.Text.RegularExpressions;
using TaxVision.Gateway.Middleware;
using Xunit;

namespace TaxVision.Gateway.Tests.Middleware;

/// <summary>
/// Fitness del guard de consola (V2-F4-L02): toda acción cuyo <c>[AllowActorTypes]</c> efectivo es solo PlatformAdmin
/// (o PlatformAdmin + Service) debe caer en una ruta de plataforma; y ninguna acción que acepte un actor de oficina
/// puede caer en una, porque el guard dejaría fuera al CRM. Escanea las fuentes de los controladores .NET (como
/// PlatformEndpointFitnessTests); Communication (Node) queda fuera del barrido.
/// </summary>
public sealed class PlatformRouteGuardCoverageTests
{
    private static readonly string[] OfficeActors = ["TenantEmployee", "TenantAdmin", "CustomerPortal"];
    private static readonly HashSet<string> OperatorActors = ["PlatformAdmin", "Service"];

    private static readonly Regex HttpAttribute = new(
        @"\bHttp(?<verb>Get|Post|Put|Delete|Patch|Head|Options)\b(\s*\(\s*""(?<template>[^""]*)"")?",
        RegexOptions.Compiled
    );
    private static readonly Regex RouteAttribute = new(
        @"\bRoute\s*\(\s*""(?<template>[^""]*)""",
        RegexOptions.Compiled
    );
    private static readonly Regex ActorTypeName = new(@"ActorType\.(?<name>\w+)", RegexOptions.Compiled);
    private static readonly Regex ClassDeclaration = new(@"\bclass\s+(?<name>\w+)", RegexOptions.Compiled);
    private static readonly Regex MethodName = new(@"(?<name>\w+)\s*(<[^>()]*>)?\s*\(", RegexOptions.Compiled);
    private static readonly Regex RouteParameter = new(@"\{[^}]*\}", RegexOptions.Compiled);

    // El guard deja estas rutas al servicio a propósito: el login de la consola, su MFA y su logout (los decide Auth).
    private static readonly string[] LeftToTheService = ["auth/platform/console/"];

    private const string SampleId = "0d1f6a9e-0f0a-4d7f-9a1e-2f2a0c1b7c11";

    [Fact]
    public void Every_operator_only_route_is_a_platform_route()
    {
        var missing = Endpoints()
            .Where(endpoint => endpoint.IsOperatorOnly)
            .Where(endpoint =>
                !LeftToTheService.Any(prefix => endpoint.Route.StartsWith(prefix, StringComparison.Ordinal))
            )
            .Where(endpoint => !PlatformRouteGuardMiddleware.IsPlatformRoute(endpoint.Verb, endpoint.SamplePath))
            .Select(endpoint => endpoint.Describe())
            .Distinct()
            .Order(StringComparer.Ordinal)
            .ToList();

        Assert.True(
            missing.Count == 0,
            $"Rutas solo de operador que el guard no clasifica como de plataforma ({missing.Count}); agregarlas a "
                + "OperatorOnlyRoutes de PlatformRouteGuardMiddleware:\n  "
                + string.Join("\n  ", missing)
        );
    }

    [Fact]
    public void No_office_route_is_a_platform_route()
    {
        var blocked = Endpoints()
            .Where(endpoint => endpoint.IsReachableByOffice)
            .Where(endpoint => PlatformRouteGuardMiddleware.IsPlatformRoute(endpoint.Verb, endpoint.SamplePath))
            .Select(endpoint => endpoint.Describe())
            .Distinct()
            .Order(StringComparer.Ordinal)
            .ToList();

        Assert.True(
            blocked.Count == 0,
            $"Rutas que aceptan un actor de oficina y el guard trata como de plataforma ({blocked.Count}); el CRM "
                + "quedaría fuera:\n  "
                + string.Join("\n  ", blocked)
        );
    }

    // El barrido encuentra controladores: si el parser se rompe, las dos reglas pasarían en vacío.
    [Fact]
    public void The_scan_finds_operator_and_office_routes()
    {
        var endpoints = Endpoints();

        Assert.Contains(endpoints, e => e.IsOperatorOnly && e.Route == "growth/codes" && e.Verb == "POST");
        Assert.Contains(endpoints, e => e.IsReachableByOffice && e.Route == "tenants/current");
    }

    private sealed record Endpoint(string Key, string Verb, string Route, IReadOnlySet<string>? Actors, bool Anonymous)
    {
        public string SamplePath => "/" + RouteParameter.Replace(Route, SampleId);

        public bool IsOperatorOnly =>
            !Anonymous && Actors is { } actors && actors.Contains("PlatformAdmin") && actors.IsSubsetOf(OperatorActors);

        // Sin [AllowActorTypes] la acción la alcanza cualquier token autenticado, también el del CRM.
        public bool IsReachableByOffice => !Anonymous && (Actors is null || Actors.Overlaps(OfficeActors));

        public string Describe() => $"{Verb} {Route} ({Key})";
    }

    private static List<Endpoint> Endpoints()
    {
        var root = Path.Combine(RepoRoot().FullName, "src", "Services");
        var sep = Path.DirectorySeparatorChar;

        return Directory
            .EnumerateFiles(root, "*Controller.cs", SearchOption.AllDirectories)
            .Where(file =>
                file.Contains($"{sep}Controllers{sep}", StringComparison.Ordinal)
                && !file.Contains($"{sep}bin{sep}", StringComparison.Ordinal)
                && !file.Contains($"{sep}obj{sep}", StringComparison.Ordinal)
                && !file.Contains($"{sep}node_modules{sep}", StringComparison.Ordinal)
            )
            .SelectMany(file => Parse(file, Path.GetRelativePath(root, file).Split(sep)[0]))
            .ToList();
    }

    // Une los atributos de varias líneas y los asigna a la clase o a la acción que sigue.
    private static IEnumerable<Endpoint> Parse(string file, string service)
    {
        var endpoints = new List<Endpoint>();
        string? controllerAttributes = null;
        string? controllerName = null;
        var pending = new StringBuilder();
        var depth = 0;

        foreach (var raw in File.ReadLines(file))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith("//", StringComparison.Ordinal))
                continue;

            if (depth > 0 || line.StartsWith('['))
            {
                pending.Append(' ').Append(line);
                depth += BracketBalance(line);
                continue;
            }

            var classMatch = ClassDeclaration.Match(line);
            if (classMatch.Success)
            {
                if (classMatch.Groups["name"].Value.EndsWith("Controller", StringComparison.Ordinal))
                {
                    controllerName = classMatch.Groups["name"].Value;
                    controllerAttributes = pending.ToString();
                }
            }
            else if (
                controllerAttributes is not null
                && pending.Length > 0
                && HttpAttribute.IsMatch(pending.ToString())
            )
            {
                var method = MethodName.Match(line);
                if (method.Success)
                    endpoints.AddRange(
                        Expand(
                            $"{service}/{Path.GetFileName(file)}::{controllerName}.{method.Groups["name"].Value}",
                            controllerAttributes,
                            pending.ToString()
                        )
                    );
            }

            pending.Clear();
        }

        return endpoints;
    }

    private static IEnumerable<Endpoint> Expand(string key, string controller, string action)
    {
        var actorSource = action.Contains("AllowActorTypes(", StringComparison.Ordinal) ? action : controller;
        IReadOnlySet<string>? actors = actorSource.Contains("AllowActorTypes(", StringComparison.Ordinal)
            ? ActorTypeName
                .Matches(Slice(actorSource, "AllowActorTypes("))
                .Select(match => match.Groups["name"].Value)
                .ToHashSet()
            : null;
        var anonymous =
            action.Contains("AllowAnonymous", StringComparison.Ordinal)
            || controller.Contains("AllowAnonymous", StringComparison.Ordinal);
        var classRoutes = RouteAttribute
            .Matches(controller)
            .Select(match => match.Groups["template"].Value)
            .DefaultIfEmpty("")
            .ToList();

        foreach (Match http in HttpAttribute.Matches(action))
        {
            var verb = http.Groups["verb"].Value.ToUpperInvariant();
            var template = http.Groups["template"].Value;
            var routes =
                template.StartsWith('~') || template.StartsWith('/')
                    ? [template.TrimStart('~', '/')]
                    : classRoutes.Select(prefix => string.Join('/', new[] { prefix, template }.Where(p => p != "")));

            foreach (var route in routes)
                yield return new Endpoint(key, verb, route, actors, anonymous);
        }
    }

    // Recorta el texto desde el atributo hasta su paréntesis de cierre.
    private static string Slice(string text, string marker)
    {
        var start = text.IndexOf(marker, StringComparison.Ordinal);
        var end = text.IndexOf(')', start);
        return end < 0 ? text[start..] : text[start..(end + 1)];
    }

    // Balance de corchetes fuera de cadenas, para atributos en varias líneas.
    private static int BracketBalance(string line)
    {
        var balance = 0;
        var inString = false;
        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (c == '"' && (i == 0 || line[i - 1] != '\\'))
                inString = !inString;
            else if (!inString && c == '[')
                balance++;
            else if (!inString && c == ']')
                balance--;
        }
        return balance;
    }

    private static DirectoryInfo RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "TaxVision.slnx")))
            dir = dir.Parent;

        return dir
            ?? throw new InvalidOperationException(
                "Could not locate the repo root (TaxVision.slnx) from the test output directory."
            );
    }
}
