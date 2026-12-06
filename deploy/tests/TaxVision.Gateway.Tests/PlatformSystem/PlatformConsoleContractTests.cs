using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using BuildingBlocks.Platform.Ops;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using TaxVision.Gateway.PlatformSystem;
using Xunit;

namespace TaxVision.Gateway.Tests.PlatformSystem;

/// <summary>
/// Contrato con la consola de plataforma para <c>/platform/system/*</c>: las rutas que llama la consola existen en el
/// Gateway y los campos que lee o manda existen con el mismo tipo JSON. Lee el manifiesto
/// <c>TaxOffix_PlatformConsole/contracts/platform-api.contract.json</c> (o la variable
/// <c>TAXOFFIX_CONSOLE_CONTRACT</c>); sin el repo de la consola, la prueba se salta.
/// </summary>
public sealed class PlatformConsoleContractTests
{
    // Las respuestas son IResult: el tipo de cada ruta se declara aquí.
    private static readonly Dictionary<string, Type> Responses = new(StringComparer.Ordinal)
    {
        ["GET /platform/system/health"] = typeof(SystemHealthResponse),
        ["GET /platform/system/jobs"] = typeof(SystemJobsResponse),
        ["GET /platform/system/messaging"] = typeof(SystemMessagingResponse),
        ["POST /platform/system/messaging/{service}/dead-letters/{id}/replay"] = typeof(DeadLetterActionResponse),
        ["POST /platform/system/messaging/{service}/dead-letters/{id}/discard"] = typeof(DeadLetterActionResponse),
    };

    private static readonly Dictionary<string, Type> Requests = new(StringComparer.Ordinal)
    {
        ["POST /platform/system/messaging/{service}/dead-letters/{id}/replay"] = typeof(DeadLetterActionBody),
        ["POST /platform/system/messaging/{service}/dead-letters/{id}/discard"] = typeof(DeadLetterActionBody),
    };

    [GatewayConsoleContractFact]
    public async Task Console_contract_matches_the_gateway_endpoints()
    {
        var manifestPath = ManifestPath()!;
        Assert.True(
            File.Exists(manifestPath),
            $"TAXOFFIX_CONSOLE_CONTRACT apunta a un archivo que no existe: {manifestPath}"
        );
        using var manifest = JsonDocument.Parse(await File.ReadAllTextAsync(manifestPath));
        var types = manifest.RootElement.GetProperty("types");
        var endpoints = manifest
            .RootElement.GetProperty("endpoints")
            .EnumerateArray()
            .Where(e => e.GetProperty("service").GetString() == "Gateway")
            .ToList();
        Assert.NotEmpty(endpoints);

        var routes = await MappedRoutesAsync();
        var check = new Shapes(types);
        foreach (var endpoint in endpoints)
        {
            var id = endpoint.GetProperty("id").GetString()!;
            var method = endpoint.GetProperty("method").GetString()!;
            var path = Normalize(endpoint.GetProperty("path").GetString()!);
            if (!routes.Contains((method, path)))
            {
                check.Errors.Add($"{id}: el Gateway no tiene esa ruta");
                continue;
            }
            if (endpoint.GetProperty("query").GetArrayLength() > 0)
                check.Errors.Add($"{id}: la consola manda query y el Gateway no lee ninguna");
            if (endpoint.GetProperty("request").ValueKind == JsonValueKind.Object)
            {
                if (Requests.TryGetValue(id, out var body))
                    check.Request(endpoint.GetProperty("request"), body, id);
                else
                    check.Errors.Add($"{id}: la consola manda cuerpo y la prueba no sabe qué tipo lo recibe");
            }
            if (endpoint.GetProperty("response").GetString() is { } response)
            {
                if (Responses.TryGetValue(id, out var type))
                    check.Response(response, type, id);
                else
                    check.Errors.Add($"{id}: la prueba no sabe qué tipo responde");
            }
        }

        Assert.True(
            check.Errors.Count == 0,
            $"Contrato con la consola, servicio Gateway: {check.Errors.Count} desajuste(s).\n"
                + string.Join('\n', check.Errors)
        );
    }

    /// <summary>Rutas que registra <c>MapPlatformSystem</c>, sin restricciones (<c>{id:guid}</c> → <c>{}</c>).</summary>
    private static async Task<HashSet<(string, string)>> MappedRoutesAsync()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
        builder.WebHost.UseSetting(WebHostDefaults.PreventHostingStartupKey, "true");
        builder.Services.AddSingleton<IJobRunStore, NoJobs>();
        builder.Services.AddPlatformSystem(builder.Configuration);
        builder.Services.AddAuthorization();
        await using var app = builder.Build();
        app.MapPlatformSystem();
        return ((IEndpointRouteBuilder)app)
            .DataSources.SelectMany(d => d.Endpoints)
            .OfType<RouteEndpoint>()
            .SelectMany(e =>
                (e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? []).Select(m =>
                    (m, Normalize(e.RoutePattern.RawText!))
                )
            )
            .ToHashSet();
    }

    private static string Normalize(string path) =>
        "/" + string.Join('/', path.Trim('/').Split('/').Select(s => s.StartsWith('{') ? "{}" : s.ToLowerInvariant()));

    internal static string? ManifestPath()
    {
        var configured = Environment.GetEnvironmentVariable("TAXOFFIX_CONSOLE_CONTRACT");
        if (!string.IsNullOrWhiteSpace(configured))
            return configured;
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (!File.Exists(Path.Combine(dir.FullName, "TaxVision.slnx")))
                continue;
            var path = Path.Combine(
                dir.Parent?.FullName ?? dir.FullName,
                "TaxOffix_PlatformConsole",
                "contracts",
                "platform-api.contract.json"
            );
            return File.Exists(path) ? path : null;
        }
        return null;
    }

    private sealed class NoJobs : IJobRunStore
    {
        public Task<JobRunSnapshot?> GetAsync(string service, string job, CancellationToken ct = default) =>
            Task.FromResult<JobRunSnapshot?>(null);

        public Task SaveAsync(JobRunSnapshot snapshot, TimeSpan timeToLive, CancellationToken ct = default) =>
            Task.CompletedTask;

        public Task<IReadOnlyList<JobRunSnapshot>> ListAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<JobRunSnapshot>>([]);
    }

    /// <summary>Compara la gramática del manifiesto con los tipos CLR (el Gateway no tiene conversor global de enums).</summary>
    private sealed class Shapes(JsonElement types)
    {
        private readonly NullabilityInfoContext _nullability = new();
        private readonly HashSet<(string, Type)> _seen = [];

        public List<string> Errors { get; } = [];

        public void Response(string text, Type type, string where)
        {
            var core = Split(text).Core;
            var clr = Nullable.GetUnderlyingType(type) ?? type;
            if (core is "unknown" or "null")
                return;
            if (core.EndsWith("[]", StringComparison.Ordinal))
            {
                if (Element(clr) is { } element)
                    Response(core[..^2], element, $"{where}[]");
                else
                    Errors.Add($"{where}: la consola espera una lista y el Gateway manda {clr.Name}");
                return;
            }
            switch (core)
            {
                case "string":
                    Expect(IsText(clr), where, "texto", clr);
                    return;
                case "number":
                    Expect(IsNumber(clr), where, "número", clr);
                    return;
                case "boolean":
                    Expect(clr == typeof(bool), where, "booleano", clr);
                    return;
            }
            if (core.StartsWith("enum<", StringComparison.Ordinal))
            {
                if (!clr.IsEnum || clr.GetCustomAttribute<JsonConverterAttribute>() is null)
                {
                    Errors.Add($"{where}: la consola espera texto (enum) y el Gateway manda {clr.Name} como número");
                    return;
                }
                var missing = core[5..^1].Split('|').Where(v => !Enum.GetNames(clr).Contains(v)).ToArray();
                if (missing.Length > 0)
                    Errors.Add($"{where}: {clr.Name} no tiene los valores {string.Join(", ", missing)}");
                return;
            }
            if (!types.TryGetProperty(core, out var fields))
            {
                Errors.Add($"{where}: el manifiesto no define el tipo {core}");
                return;
            }
            if (IsText(clr) || IsNumber(clr) || clr == typeof(bool) || Element(clr) is not null)
            {
                Errors.Add($"{where}: la consola espera el objeto {core} y el Gateway manda {clr.Name}");
                return;
            }
            if (!_seen.Add((core, clr)))
                return;
            var properties = clr.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .ToDictionary(p => JsonNamingPolicy.CamelCase.ConvertName(p.Name), StringComparer.Ordinal);
            foreach (var field in fields.EnumerateObject())
            {
                var (_, fieldNullable, fieldOptional) = Split(field.Value.GetString()!);
                if (!properties.TryGetValue(field.Name, out var property))
                {
                    if (!fieldOptional)
                        Errors.Add($"{where}.{field.Name}: {clr.Name} no lo manda");
                    continue;
                }
                Response(field.Value.GetString()!.TrimEnd('?'), property.PropertyType, $"{where}.{field.Name}");
                if (!fieldNullable && !fieldOptional && MayBeNull(property))
                    Errors.Add($"{where}.{field.Name}: {clr.Name} lo puede mandar null y la consola no lo espera null");
            }
        }

        public void Request(JsonElement shape, Type type, string where)
        {
            var properties = type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .ToDictionary(p => p.Name, StringComparer.OrdinalIgnoreCase);
            foreach (var field in shape.EnumerateObject())
            {
                if (!properties.TryGetValue(field.Name, out var property))
                {
                    Errors.Add($"{where}.{field.Name}: {type.Name} no tiene ese campo (se ignora)");
                    continue;
                }
                var core = field.Value.ValueKind == JsonValueKind.String ? Split(field.Value.GetString()!).Core : "";
                var clr = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
                if (core == "string")
                    Expect(IsText(clr) || IsNumber(clr), $"{where}.{field.Name}", "texto", clr);
                else if (core == "number")
                    Expect(IsNumber(clr), $"{where}.{field.Name}", "número", clr);
                else if (core == "boolean")
                    Expect(clr == typeof(bool), $"{where}.{field.Name}", "booleano", clr);
            }
        }

        private static (string Core, bool Nullable, bool Optional) Split(string text)
        {
            var rest = text.Trim();
            var optional = rest.EndsWith('?');
            if (optional)
                rest = rest[..^1];
            var nullable = rest.EndsWith(" | null", StringComparison.Ordinal);
            if (nullable)
                rest = rest[..^" | null".Length];
            return (rest, nullable, optional);
        }

        private bool MayBeNull(PropertyInfo property) =>
            Nullable.GetUnderlyingType(property.PropertyType) is not null
            || (
                !property.PropertyType.IsValueType
                && _nullability.Create(property).ReadState == NullabilityState.Nullable
            );

        private static Type? Element(Type type)
        {
            if (type == typeof(string))
                return null;
            if (type.IsArray)
                return type.GetElementType();
            return type.GetInterfaces()
                .Append(type)
                .Where(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IEnumerable<>))
                .Select(i => i.GetGenericArguments()[0])
                .FirstOrDefault();
        }

        private static bool IsText(Type type) =>
            type == typeof(string)
            || type == typeof(Guid)
            || type == typeof(DateTime)
            || type == typeof(DateTimeOffset)
            || type == typeof(DateOnly)
            || type == typeof(TimeOnly);

        private static bool IsNumber(Type type) =>
            type == typeof(int)
            || type == typeof(long)
            || type == typeof(short)
            || type == typeof(decimal)
            || type == typeof(double)
            || type == typeof(float);

        private void Expect(bool ok, string where, string expected, Type actual)
        {
            if (!ok)
                Errors.Add($"{where}: la consola espera {expected} y el Gateway manda {actual.Name}");
        }
    }
}

/// <summary>Se salta si no está el manifiesto de la consola (repo hermano o variable de entorno).</summary>
public sealed class GatewayConsoleContractFactAttribute : FactAttribute
{
    public GatewayConsoleContractFactAttribute()
    {
        if (PlatformConsoleContractTests.ManifestPath() is null)
            Skip =
                "No está el manifiesto de la consola: clona TaxOffix_PlatformConsole junto al backend o define "
                + "TAXOFFIX_CONSOLE_CONTRACT con la ruta de contracts/platform-api.contract.json.";
    }
}
