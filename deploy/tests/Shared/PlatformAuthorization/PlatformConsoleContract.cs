using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ActionConstraints;
using Microsoft.AspNetCore.Mvc.ApplicationParts;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

namespace TaxVision.Testing.PlatformAuthorization;

/// <summary>Ajustes por servicio del contrato con la consola de plataforma.</summary>
public sealed class PlatformConsoleContractOptions
{
    /// <summary>Tipo de la respuesta cuando la acción no lo declara («GET /ruta» → tipo).</summary>
    public Dictionary<string, Type> Responses { get; } = new(StringComparer.Ordinal);
}

/// <summary>Se omite, con el motivo, si no está el manifiesto de la consola (CI del backend sin el otro repo).</summary>
public sealed class PlatformConsoleContractFactAttribute : FactAttribute
{
    public PlatformConsoleContractFactAttribute()
    {
        if (PlatformConsoleContract.ManifestPath() is null)
            Skip =
                "No está el contrato de la consola: clona TaxOffix_PlatformConsole junto a este repo o define "
                + PlatformConsoleContract.ManifestVariable
                + " con la ruta de contracts/platform-api.contract.json.";
    }
}

/// <summary>
/// Contrato backend ↔ consola de plataforma (V2-F9-L02, PA-F10-04). La consola publica en
/// <c>contracts/platform-api.contract.json</c> cada endpoint que llama con la query y el cuerpo que manda y los campos
/// que lee (lo genera y lo comprueba su propia spec). Aquí, por reflexión sobre los controladores y DTO reales del
/// servicio: cada endpoint existe con su verbo y su ruta, lee cada parámetro de query y cada campo del cuerpo, y su
/// respuesta trae cada campo con el tipo JSON que espera la consola (camelCase y enums como texto, como en todos los
/// Program.cs). Un cambio de forma en un DTO que la consola usa → rojo.
/// </summary>
public static class PlatformConsoleContract
{
    public const string ManifestVariable = "TAXOFFIX_CONSOLE_CONTRACT";

    private static readonly string[] Numeric =
    [
        "System.Byte",
        "System.SByte",
        "System.Int16",
        "System.UInt16",
        "System.Int32",
        "System.UInt32",
        "System.Int64",
        "System.UInt64",
        "System.Single",
        "System.Double",
        "System.Decimal",
    ];

    private static readonly string[] StringLike =
    [
        "System.String",
        "System.Guid",
        "System.DateTime",
        "System.DateTimeOffset",
        "System.DateOnly",
        "System.TimeOnly",
        "System.TimeSpan",
        "System.Char",
        "System.Uri",
    ];

    // Cualquier JSON vale: no se puede comprobar más.
    private static readonly string[] Opaque =
    [
        "System.Object",
        "System.Text.Json.JsonElement",
        "System.Text.Json.JsonDocument",
        "System.Text.Json.Nodes.JsonNode",
        "System.Text.Json.Nodes.JsonObject",
    ];

    /// <summary>Variable de entorno, o el repo de la consola junto a este (<c>../TaxOffix_PlatformConsole</c>).</summary>
    public static string? ManifestPath()
    {
        var fromEnvironment = Environment.GetEnvironmentVariable(ManifestVariable);
        if (!string.IsNullOrWhiteSpace(fromEnvironment))
            return fromEnvironment;
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "TaxVision.slnx")))
            dir = dir.Parent;
        if (dir?.Parent is null)
            return null;
        var path = Path.Combine(
            dir.Parent.FullName,
            "TaxOffix_PlatformConsole",
            "contracts",
            "platform-api.contract.json"
        );
        return File.Exists(path) ? path : null;
    }

    public static void Verify(string service, Assembly apiAssembly, PlatformConsoleContractOptions? options = null)
    {
        options ??= new PlatformConsoleContractOptions();
        var path = ManifestPath() ?? throw new InvalidOperationException("Sin manifiesto de la consola.");
        // Ruta configurada a mano que no existe: error de configuración, no se salta.
        Assert.True(File.Exists(path), $"{ManifestVariable} apunta a un archivo que no existe: {path}");
        var manifest = ConsoleManifest.Load(path);
        var endpoints = manifest.Endpoints.Where(e => e.Service == service).ToList();
        var actions = Actions(apiAssembly);
        var check = new ShapeCheck(manifest.Types);

        foreach (var endpoint in endpoints)
        {
            var action = Match(endpoint, actions);
            if (action is null)
            {
                check.Errors.Add($"{endpoint.Id}: no hay acción con ese verbo y esa ruta");
                continue;
            }
            var name = $"{action.Descriptor.ControllerName}Controller.{action.Descriptor.ActionName}";
            CheckQuery(endpoint, action, name, check);
            CheckRequest(endpoint, action.Descriptor, name, check);
            if (endpoint.Response is null)
                continue;
            var responseType = options.Responses.GetValueOrDefault(endpoint.Id) ?? ResponseType(action.Descriptor);
            if (responseType is null)
            {
                check.Errors.Add(
                    $"{endpoint.Id}: {name} no declara su respuesta ([ProducesResponseType<T>(200)] o binding en la prueba)"
                );
                continue;
            }
            check.Response(endpoint.Response, responseType, $"{endpoint.Id} → {responseType.Name}");
        }

        Assert.True(
            check.Errors.Count == 0,
            $"Contrato con la consola ({Path.GetFileName(path)}), servicio {service}: {check.Errors.Count} desajuste(s)."
                + Environment.NewLine
                + string.Join(Environment.NewLine, check.Errors)
        );
    }

    // ---------- Endpoints reales: los descriptores de MVC con las convenciones de [ApiController] ----------

    private sealed record BackendAction(ControllerActionDescriptor Descriptor, string[] Methods, string[] Segments);

    private static List<BackendAction> Actions(Assembly apiAssembly)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
        builder.Logging.ClearProviders();
        builder
            .Services.AddControllers()
            .ConfigureApplicationPartManager(m =>
            {
                m.ApplicationParts.Clear();
                m.ApplicationParts.Add(new AssemblyPart(apiAssembly));
            });
        using var app = builder.Build();
        return app
            .Services.GetRequiredService<IActionDescriptorCollectionProvider>()
            .ActionDescriptors.Items.OfType<ControllerActionDescriptor>()
            .Where(d => d.AttributeRouteInfo?.Template is not null)
            .Select(d => new BackendAction(
                d,
                d.ActionConstraints?.OfType<HttpMethodActionConstraint>().SelectMany(c => c.HttpMethods).ToArray()
                    ?? [],
                Segments(d.AttributeRouteInfo!.Template!)
            ))
            .ToList();
    }

    private static string[] Segments(string path) =>
        path.TrimStart('~').Split('/', StringSplitOptions.RemoveEmptyEntries);

    private static bool IsParameter(string segment) => segment.StartsWith('{') && segment.EndsWith('}');

    private static string ParameterName(string segment) =>
        segment.Trim('{', '}').TrimStart('*').Split(':', '=', '?')[0];

    /// <summary>Un literal de la consola cabe en un parámetro si respeta su restricción (guid, int…).</summary>
    private static bool LiteralFits(string parameter, string literal)
    {
        var constraints = parameter.Trim('{', '}').Split(':').Skip(1).Select(c => c.Split('(')[0]).ToArray();
        if (constraints.Contains("guid"))
            return Guid.TryParse(literal, out _);
        if (constraints.Contains("int") || constraints.Contains("long"))
            return long.TryParse(literal, out _);
        return true;
    }

    private static BackendAction? Match(ConsoleEndpoint endpoint, List<BackendAction> actions)
    {
        var wanted = Segments(endpoint.Path);
        BackendAction? best = null;
        var bestScore = -1;
        foreach (var action in actions)
        {
            if (
                action.Methods.Length > 0
                && !action.Methods.Contains(endpoint.Method, StringComparer.OrdinalIgnoreCase)
            )
                continue;
            if (action.Segments.Length != wanted.Length)
                continue;
            var score = 0;
            var fits = true;
            for (var i = 0; i < wanted.Length && fits; i++)
            {
                var (console, backend) = (wanted[i], action.Segments[i]);
                if (IsParameter(console))
                    fits = IsParameter(backend);
                else if (IsParameter(backend))
                    fits = LiteralFits(backend, console);
                else
                {
                    fits = string.Equals(console, backend, StringComparison.OrdinalIgnoreCase);
                    score++;
                }
            }
            if (fits && score > bestScore)
                (best, bestScore) = (action, score);
        }
        return best;
    }

    // ---------- Query y cuerpo ----------

    private static void CheckQuery(ConsoleEndpoint endpoint, BackendAction action, string name, ShapeCheck check)
    {
        if (endpoint.Query.Length == 0)
            return;
        var route = action
            .Segments.Where(IsParameter)
            .Select(ParameterName)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var parameter in action.Descriptor.Parameters.OfType<ControllerParameterDescriptor>())
        {
            var source = parameter.BindingInfo?.BindingSource;
            var type = parameter.ParameterType;
            var fromQuery = source == BindingSource.Query;
            var implicitQuery =
                (source is null || source == BindingSource.ModelBinding)
                && IsSimple(type)
                && !route.Contains(parameter.Name);
            if (!fromQuery && !implicitQuery)
                continue;
            if (IsSimple(type))
            {
                names.Add(parameter.BindingInfo?.BinderModelName ?? parameter.Name);
                continue;
            }
            foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
                names.Add(property.GetCustomAttribute<FromQueryAttribute>()?.Name ?? property.Name);
        }
        foreach (var query in endpoint.Query.Where(q => !names.Contains(q)))
            check.Errors.Add($"{endpoint.Id}: la consola manda ?{query} y {name} no lo lee");
    }

    private static void CheckRequest(
        ConsoleEndpoint endpoint,
        ControllerActionDescriptor descriptor,
        string name,
        ShapeCheck check
    )
    {
        if (endpoint.Request is not { ValueKind: JsonValueKind.Object } request)
            return;
        var body = descriptor
            .Parameters.OfType<ControllerParameterDescriptor>()
            .FirstOrDefault(p =>
                (
                    p.BindingInfo?.BindingSource == BindingSource.Body
                    || (p.BindingInfo?.BindingSource is null && !IsSimple(p.ParameterType))
                ) && IsDeserializable(p.ParameterType)
            );
        if (body is null)
        {
            var fields = request.EnumerateObject().Select(f => f.Name).ToArray();
            if (fields.Length > 0)
                check.Errors.Add(
                    $"{endpoint.Id}: la consola manda cuerpo ({string.Join(", ", fields)}) y {name} no lo lee"
                );
            return;
        }
        check.Request(request, body.ParameterType, $"{endpoint.Id} cuerpo {Unwrap(body.ParameterType).Name}");
    }

    /// <summary>ActionResult&lt;T&gt; o T directo; si no, el [ProducesResponseType] 2xx más bajo.</summary>
    private static Type? ResponseType(ControllerActionDescriptor descriptor)
    {
        var returned = descriptor.MethodInfo.ReturnType;
        if (
            returned.IsGenericType
            && returned.GetGenericTypeDefinition() is var open
            && (open == typeof(Task<>) || open == typeof(ValueTask<>))
        )
            returned = returned.GetGenericArguments()[0];
        if (returned.IsGenericType && returned.GetGenericTypeDefinition() == typeof(ActionResult<>))
            return returned.GetGenericArguments()[0];
        var opaqueResult =
            typeof(IActionResult).IsAssignableFrom(returned)
            || typeof(IResult).IsAssignableFrom(returned)
            || returned == typeof(void)
            || returned == typeof(Task)
            || returned == typeof(ValueTask);
        if (!opaqueResult)
            return returned;
        return descriptor
            .MethodInfo.GetCustomAttributes(inherit: true)
            .Concat(descriptor.ControllerTypeInfo.GetCustomAttributes(inherit: true))
            .OfType<Microsoft.AspNetCore.Mvc.ApiExplorer.IApiResponseMetadataProvider>()
            .Where(m => m.StatusCode is >= 200 and < 300 && m.Type is not null && m.Type != typeof(void))
            .OrderBy(m => m.StatusCode)
            .Select(m => m.Type)
            .FirstOrDefault();
    }

    // ---------- Tipos ----------

    internal static Type Unwrap(Type type) => Nullable.GetUnderlyingType(type) ?? type;

    internal static bool IsNumeric(Type type) => Numeric.Contains(Unwrap(type).FullName);

    internal static bool IsStringLike(Type type) => StringLike.Contains(Unwrap(type).FullName) || Unwrap(type).IsEnum;

    internal static bool IsBoolean(Type type) => Unwrap(type) == typeof(bool);

    internal static bool IsOpaque(Type type) => Opaque.Contains(Unwrap(type).FullName);

    private static bool IsSimple(Type type) =>
        IsNumeric(type)
        || IsStringLike(type)
        || IsBoolean(type)
        || (TryElement(type, out var element) && (IsNumeric(element) || IsStringLike(element)));

    private static bool IsDeserializable(Type type)
    {
        var t = Unwrap(type);
        var ns = t.Namespace ?? string.Empty;
        return !t.IsInterface
            && !t.IsAbstract
            && !IsSimple(t)
            && !ns.StartsWith("Microsoft.", StringComparison.Ordinal)
            && !ns.StartsWith("Wolverine", StringComparison.Ordinal)
            && t != typeof(CancellationToken);
    }

    internal static bool TryElement(Type type, out Type element)
    {
        element = typeof(object);
        if (type == typeof(string))
            return false;
        if (type.IsArray)
        {
            element = type.GetElementType()!;
            return true;
        }
        if (TryDictionary(type, out _))
            return false;
        var enumerable =
            (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IEnumerable<>))
                ? type
                : type.GetInterfaces()
                    .FirstOrDefault(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IEnumerable<>));
        if (enumerable is null)
            return false;
        element = enumerable.GetGenericArguments()[0];
        return true;
    }

    internal static bool TryDictionary(Type type, out Type value)
    {
        value = typeof(object);
        var candidates = type.GetInterfaces().Append(type);
        var dictionary = candidates.FirstOrDefault(i =>
            i.IsGenericType
            && (
                i.GetGenericTypeDefinition() == typeof(IDictionary<,>)
                || i.GetGenericTypeDefinition() == typeof(IReadOnlyDictionary<,>)
            )
            && i.GetGenericArguments()[0] == typeof(string)
        );
        if (dictionary is null)
            return false;
        value = dictionary.GetGenericArguments()[1];
        return true;
    }

    /// <summary>Propiedades como las escribe System.Text.Json con las opciones web (camelCase).</summary>
    internal static IEnumerable<(string Json, PropertyInfo Property)> JsonProperties(Type type) =>
        type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.GetMethod is { IsPublic: true } && p.GetIndexParameters().Length == 0)
            .Where(p =>
                p.GetCustomAttribute<JsonIgnoreAttribute>() is not { Condition: JsonIgnoreCondition.Always }
                && p.GetCustomAttribute<JsonExtensionDataAttribute>() is null
            )
            .Select(p =>
                (
                    p.GetCustomAttribute<JsonPropertyNameAttribute>()?.Name
                        ?? JsonNamingPolicy.CamelCase.ConvertName(p.Name),
                    p
                )
            );

    /// <summary>Nombres de un enum como texto (JsonStringEnumConverter sin política de nombres).</summary>
    internal static HashSet<string> EnumNames(Type type)
    {
        var t = Unwrap(type);
        return t.GetFields(BindingFlags.Public | BindingFlags.Static)
            .Select(f => f.GetCustomAttribute<JsonStringEnumMemberNameAttribute>()?.Name ?? f.Name)
            .ToHashSet(StringComparer.Ordinal);
    }
}

/// <summary>Un endpoint del manifiesto de la consola.</summary>
internal sealed record ConsoleEndpoint(
    string Id,
    string Service,
    string Method,
    string Path,
    string[] Query,
    JsonElement? Request,
    string? Response
);

/// <summary>Manifiesto de la consola: endpoints y tipos con nombre (campo → expresión de tipo).</summary>
internal sealed record ConsoleManifest(
    IReadOnlyList<ConsoleEndpoint> Endpoints,
    IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> Types
)
{
    public static ConsoleManifest Load(string path)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        var root = doc.RootElement;
        var endpoints = root.GetProperty("endpoints")
            .EnumerateArray()
            .Select(e => new ConsoleEndpoint(
                e.GetProperty("id").GetString()!,
                e.GetProperty("service").GetString()!,
                e.GetProperty("method").GetString()!,
                e.GetProperty("path").GetString()!,
                e.GetProperty("query").EnumerateArray().Select(q => q.GetString()!).ToArray(),
                e.GetProperty("request").ValueKind == JsonValueKind.Null ? null : e.GetProperty("request").Clone(),
                e.GetProperty("response").ValueKind == JsonValueKind.Null ? null : e.GetProperty("response").GetString()
            ))
            .ToList();
        var types = root.GetProperty("types")
            .EnumerateObject()
            .ToDictionary(
                t => t.Name,
                t =>
                    (IReadOnlyDictionary<string, string>)
                        t
                            .Value.EnumerateObject()
                            .ToDictionary(f => f.Name, f => f.Value.GetString()!, StringComparer.Ordinal),
                StringComparer.Ordinal
            );
        return new ConsoleManifest(endpoints, types);
    }
}

/// <summary>
/// Expresión de tipo del manifiesto: <c>string | number | boolean | unknown | null | enum&lt;A|B&gt; | map&lt;T&gt; |
/// Nombre</c>, con <c>[]</c> por cada nivel de lista, <c> | null</c> si puede ser null y <c>?</c> si puede faltar.
/// </summary>
internal sealed record TypeExpression(string Base, int Depth, bool Nullable, bool Optional)
{
    public static TypeExpression Parse(string text)
    {
        var rest = text.Trim();
        var optional = rest.EndsWith('?');
        if (optional)
            rest = rest[..^1];
        var nullable = rest.EndsWith(" | null", StringComparison.Ordinal);
        if (nullable)
            rest = rest[..^" | null".Length];
        var depth = 0;
        while (rest.EndsWith("[]", StringComparison.Ordinal))
        {
            depth++;
            rest = rest[..^2];
        }
        return new TypeExpression(rest, depth, nullable, optional);
    }

    public string Element() => Base + string.Concat(Enumerable.Repeat("[]", Depth - 1));
}

/// <summary>Compara las formas del manifiesto con los tipos CLR y junta los desajustes.</summary>
internal sealed class ShapeCheck(IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> types)
{
    private readonly HashSet<(string, Type)> _seen = [];
    private readonly NullabilityInfoContext _nullability = new();

    public List<string> Errors { get; } = [];

    /// <summary>Lo que la consola lee debe venir con el mismo tipo JSON.</summary>
    public void Response(string expression, Type type, string where)
    {
        var expr = TypeExpression.Parse(expression);
        var clr = PlatformConsoleContract.Unwrap(type);
        if (PlatformConsoleContract.IsOpaque(clr) || expr.Base is "unknown" or "null")
            return;
        if (expr.Depth > 0)
        {
            if (PlatformConsoleContract.TryElement(clr, out var element))
                Response(expr.Element(), element, $"{where}[]");
            else
                Errors.Add($"{where}: la consola espera una lista y el backend manda {Describe(clr)}");
            return;
        }
        switch (expr.Base)
        {
            case "string":
                Expect(PlatformConsoleContract.IsStringLike(clr), where, "texto", clr);
                return;
            case "number":
                Expect(PlatformConsoleContract.IsNumeric(clr), where, "número", clr);
                return;
            case "boolean":
                Expect(PlatformConsoleContract.IsBoolean(clr), where, "booleano", clr);
                return;
        }
        if (expr.Base.StartsWith("enum<", StringComparison.Ordinal))
        {
            if (!clr.IsEnum)
            {
                Expect(PlatformConsoleContract.IsStringLike(clr), where, "texto (enum)", clr);
                return;
            }
            var names = PlatformConsoleContract.EnumNames(clr);
            var missing = expr.Base[5..^1].Split('|').Where(v => !names.Contains(v)).ToArray();
            if (missing.Length > 0)
                Errors.Add($"{where}: {clr.Name} no tiene los valores {string.Join(", ", missing)} que usa la consola");
            return;
        }
        if (expr.Base.StartsWith("map<", StringComparison.Ordinal))
        {
            if (PlatformConsoleContract.TryDictionary(clr, out var value))
                Response(expr.Base[4..^1], value, $"{where}{{}}");
            else if (!IsObject(clr))
                Errors.Add($"{where}: la consola espera un objeto y el backend manda {Describe(clr)}");
            return;
        }
        if (!types.TryGetValue(expr.Base, out var fields))
        {
            Errors.Add($"{where}: el manifiesto no define el tipo {expr.Base}");
            return;
        }
        if (!IsObject(clr))
        {
            Errors.Add($"{where}: la consola espera el objeto {expr.Base} y el backend manda {Describe(clr)}");
            return;
        }
        if (!_seen.Add((expr.Base, clr)))
            return;
        var properties = PlatformConsoleContract
            .JsonProperties(clr)
            .GroupBy(p => p.Json, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First().Property, StringComparer.Ordinal);
        foreach (var (field, fieldText) in fields)
        {
            var fieldExpr = TypeExpression.Parse(fieldText);
            if (!properties.TryGetValue(field, out var property))
            {
                if (!fieldExpr.Optional)
                    Errors.Add($"{where}.{field}: {clr.Name} no lo manda");
                continue;
            }
            Response(fieldText.TrimEnd('?'), property.PropertyType, $"{where}.{field}");
            if (!fieldExpr.Nullable && !fieldExpr.Optional && fieldExpr.Base != "unknown" && MayBeNull(property))
                Errors.Add($"{where}.{field}: {clr.Name} lo puede mandar null y la consola no lo espera null");
        }
    }

    /// <summary>Lo que la consola manda debe tener dónde caer (si no, el backend lo ignora en silencio).</summary>
    public void Request(JsonElement shape, Type type, string where)
    {
        var clr = PlatformConsoleContract.Unwrap(type);
        if (PlatformConsoleContract.IsOpaque(clr))
            return;
        switch (shape.ValueKind)
        {
            case JsonValueKind.String:
                RequestValue(TypeExpression.Parse(shape.GetString()!), type, where);
                return;
            case JsonValueKind.Array:
                if (PlatformConsoleContract.TryElement(clr, out var element))
                    Request(shape[0], element, $"{where}[]");
                else
                    Errors.Add($"{where}: la consola manda una lista y el backend espera {Describe(clr)}");
                return;
            case JsonValueKind.Object:
                if (PlatformConsoleContract.TryDictionary(clr, out _))
                    return;
                if (!IsObject(clr))
                {
                    Errors.Add($"{where}: la consola manda un objeto y el backend espera {Describe(clr)}");
                    return;
                }
                var properties = PlatformConsoleContract
                    .JsonProperties(clr)
                    .GroupBy(p => p.Json, StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(g => g.Key, g => g.First().Property, StringComparer.OrdinalIgnoreCase);
                foreach (var field in shape.EnumerateObject())
                {
                    if (properties.TryGetValue(field.Name, out var property))
                        Request(field.Value, property.PropertyType, $"{where}.{field.Name}");
                    else
                        Errors.Add($"{where}.{field.Name}: {clr.Name} no tiene ese campo (se ignora)");
                }
                return;
        }
    }

    private void RequestValue(TypeExpression expr, Type type, string where)
    {
        var clr = PlatformConsoleContract.Unwrap(type);
        if (expr.Depth > 0)
        {
            if (PlatformConsoleContract.TryElement(clr, out var element))
                RequestValue(TypeExpression.Parse(expr.Element()), element, $"{where}[]");
            else
                Errors.Add($"{where}: la consola manda una lista y el backend espera {Describe(clr)}");
            return;
        }
        switch (expr.Base)
        {
            case "null":
                // null en un tipo de valor no anulable rompe la deserialización (400).
                if (type.IsValueType && Nullable.GetUnderlyingType(type) is null)
                    Errors.Add($"{where}: la consola manda null y el backend espera {Describe(clr)} sin null");
                return;
            case "string":
                // Las opciones web aceptan números escritos como texto.
                Expect(
                    PlatformConsoleContract.IsStringLike(clr) || PlatformConsoleContract.IsNumeric(clr),
                    where,
                    "texto",
                    clr
                );
                return;
            case "number":
                Expect(PlatformConsoleContract.IsNumeric(clr) || clr.IsEnum, where, "número", clr);
                return;
            case "boolean":
                Expect(PlatformConsoleContract.IsBoolean(clr), where, "booleano", clr);
                return;
        }
    }

    private bool MayBeNull(PropertyInfo property) =>
        Nullable.GetUnderlyingType(property.PropertyType) is not null
        || (!property.PropertyType.IsValueType && _nullability.Create(property).ReadState == NullabilityState.Nullable);

    private static bool IsObject(Type type) =>
        !PlatformConsoleContract.IsNumeric(type)
        && !PlatformConsoleContract.IsStringLike(type)
        && !PlatformConsoleContract.IsBoolean(type)
        && !PlatformConsoleContract.TryElement(type, out _);

    private void Expect(bool ok, string where, string expected, Type actual)
    {
        if (!ok)
            Errors.Add($"{where}: la consola espera {expected} y el backend manda {Describe(actual)}");
    }

    private static string Describe(Type type) =>
        type.IsGenericType
            ? $"{type.Name.Split('`')[0]}<{string.Join(", ", type.GetGenericArguments().Select(Describe))}>"
            : type.Name;
}
