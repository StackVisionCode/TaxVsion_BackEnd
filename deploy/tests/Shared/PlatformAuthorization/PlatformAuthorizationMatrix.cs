using System.Collections.Concurrent;
using System.Net;
using System.Reflection;
using System.Security.Claims;
using System.Text;
using System.Text.Encodings.Web;
using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Permissions;
using BuildingBlocks.Web.ActorTypeAuthorization;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ApplicationParts;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace TaxVision.Testing.PlatformAuthorization;

/// <summary>Ajustes por servicio de la tabla de autorización de plataforma.</summary>
public sealed class PlatformAuthorizationMatrixOptions
{
    /// <summary>Acciones de plataforma que el operador usa sin permiso por diseño («Controller.Action» → motivo).</summary>
    public Dictionary<string, string> WithoutPermission { get; } = new(StringComparer.Ordinal);

    /// <summary>Acciones de plataforma anónimas por diseño («Controller.Action» → motivo).</summary>
    public Dictionary<string, string> Anonymous { get; } = new(StringComparer.Ordinal);

    /// <summary>Permisos de atributos propios del servicio (p. ej. «cualquiera de» en Postmaster).</summary>
    public Func<ControllerActionDescriptor, IEnumerable<string>>? ExtraPermissions { get; set; }

    /// <summary>Registro extra del servicio (policies con nombre, restricciones de ruta).</summary>
    public Action<IServiceCollection>? ConfigureServices { get; set; }
}

/// <summary>Una fila de la tabla: endpoint de plataforma y lo que respondió a cada actor.</summary>
public sealed record PlatformAuthorizationRow(
    string Action,
    string Method,
    string Url,
    IReadOnlyList<string> Permissions,
    bool OperatorOnly,
    int OperatorWithout,
    int OperatorWith,
    int OfficeAdmin,
    int Anonymous
);

/// <summary>
/// Tabla BOLA/BFLA de plataforma (V2-F9-L02). Descubre por reflexión cada acción de plataforma del ensamblado
/// (ruta con segmento admin/platform, solo PlatformAdmin en [AllowActorTypes] o permiso platform.*), levanta un
/// host de prueba con los controladores reales y la autorización real de BuildingBlocks (PermissionPolicyProvider,
/// ProjectionPermissionsSource, filtros de actor) en modo Enforce, y pide cada ruta como: operador sin permisos (403),
/// operador con sus permisos (llega a la acción), administrador de oficina con los mismos permisos (403 si la acción es
/// solo de operador) y anónimo (no llega). Un filtro de recurso corta antes de crear el controlador: no hace falta base.
/// </summary>
public static class PlatformAuthorizationMatrix
{
    public const int Reached = 299;
    private const string ActionHeader = "X-Matrix-Action";

    private static readonly ActorType[] OfficeActors =
    [
        ActorType.TenantEmployee,
        ActorType.TenantAdmin,
        ActorType.CustomerPortal,
    ];

    public static async Task<IReadOnlyList<PlatformAuthorizationRow>> AssertAsync(
        Assembly apiAssembly,
        PlatformAuthorizationMatrixOptions? options = null
    )
    {
        options ??= new PlatformAuthorizationMatrixOptions();
        var permissions = new ConcurrentDictionary<Guid, string[]>();
        var unknownPolicies = new ConcurrentBag<string>();

        await using var app = await StartAsync(apiAssembly, options, permissions, unknownPolicies);
        using var client = app.GetTestClient();

        var rows = new List<PlatformAuthorizationRow>();
        var violations = new List<string>();
        var anonymousSeen = new HashSet<string>(StringComparer.Ordinal);
        var withoutSeen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var endpoint in PlatformEndpoints(app, options))
        {
            var key = endpoint.Key;
            if (endpoint.IsAnonymous)
            {
                anonymousSeen.Add(key);
                if (!options.Anonymous.ContainsKey(key))
                    violations.Add($"{key}: endpoint de plataforma anónimo sin justificar");
                continue;
            }

            var without = await SendAsync(client, endpoint, ActorType.PlatformAdmin, [], permissions);
            var with = await SendAsync(client, endpoint, ActorType.PlatformAdmin, endpoint.Permissions, permissions);
            var office = endpoint.OperatorOnly
                ? await SendAsync(client, endpoint, ActorType.TenantAdmin, endpoint.Permissions, permissions)
                : (0, null);
            var anonymous = await SendAsync(client, endpoint, actor: null, [], permissions);

            rows.Add(
                new PlatformAuthorizationRow(
                    key,
                    endpoint.Method,
                    endpoint.Url,
                    endpoint.Permissions,
                    endpoint.OperatorOnly,
                    without.Status,
                    with.Status,
                    office.Status,
                    anonymous.Status
                )
            );

            if (options.WithoutPermission.ContainsKey(key))
            {
                withoutSeen.Add(key);
                if (without.Status != Reached)
                    violations.Add($"{key}: marcado sin permiso pero el operador sin permisos recibe {without.Status}");
            }
            else if (endpoint.Permissions.Count == 0)
                violations.Add($"{key}: endpoint de plataforma sin [HasPermission]");
            else if (without.Status != (int)HttpStatusCode.Forbidden)
                violations.Add($"{key}: operador sin permiso → {without.Status} (se esperaba 403)");

            if (with.Status != Reached || with.Action != key)
                violations.Add(
                    $"{key}: operador con {string.Join(",", endpoint.Permissions)} → {with.Status} "
                        + $"en {with.Action ?? "-"} ({endpoint.Method} {endpoint.Url}); no llega a la acción"
                );

            if (endpoint.OperatorOnly && office.Status != (int)HttpStatusCode.Forbidden)
                violations.Add($"{key}: administrador de oficina con el permiso → {office.Status} (se esperaba 403)");

            if (anonymous.Status == Reached)
                violations.Add($"{key}: anónimo llega a la acción");

            foreach (var path in ForbiddenProperties(endpoint.ResponseTypes))
                violations.Add($"{key}: la respuesta expone {path} (NR-02)");
        }

        foreach (var stale in options.Anonymous.Keys.Where(k => !anonymousSeen.Contains(k)))
            violations.Add($"{stale}: excepción anónima que ya no existe; quitarla");
        foreach (var stale in options.WithoutPermission.Keys.Where(k => !withoutSeen.Contains(k)))
            violations.Add($"{stale}: excepción sin permiso que ya no existe; quitarla");
        foreach (var policy in unknownPolicies.Distinct())
            violations.Add($"Policy con nombre sin registrar en la tabla: {policy}");

        if (rows.Count == 0 && anonymousSeen.Count == 0)
            violations.Add($"{apiAssembly.GetName().Name}: no se descubrió ningún endpoint de plataforma");

        WriteReport(apiAssembly, rows, anonymousSeen);

        if (violations.Count > 0)
            throw new Xunit.Sdk.XunitException(
                $"Tabla BOLA/BFLA de {apiAssembly.GetName().Name} ({rows.Count} endpoints):\n  "
                    + string.Join("\n  ", violations.Distinct())
            );

        return rows;
    }

    // Con PLATFORM_MATRIX_REPORT_DIR deja la tabla en CSV para el documento de revisión.
    private static void WriteReport(
        Assembly apiAssembly,
        IReadOnlyList<PlatformAuthorizationRow> rows,
        IEnumerable<string> anonymous
    )
    {
        var dir = Environment.GetEnvironmentVariable("PLATFORM_MATRIX_REPORT_DIR");
        if (string.IsNullOrWhiteSpace(dir))
            return;
        Directory.CreateDirectory(dir);
        var lines = new List<string> { "action;method;url;permissions;operatorOnly;without;with;office;anonymous" };
        lines.AddRange(
            rows.Select(r =>
                $"{r.Action};{r.Method};{r.Url};{string.Join(",", r.Permissions)};{r.OperatorOnly};"
                + $"{r.OperatorWithout};{r.OperatorWith};{r.OfficeAdmin};{r.Anonymous}"
            )
        );
        lines.AddRange(anonymous.Select(a => $"{a};;;;;anonymous;;;"));
        File.WriteAllLines(Path.Combine(dir, $"{apiAssembly.GetName().Name}.csv"), lines);
    }

    private static async Task<(int Status, string? Action)> SendAsync(
        HttpClient client,
        MatrixEndpoint endpoint,
        ActorType? actor,
        IReadOnlyCollection<string> granted,
        ConcurrentDictionary<Guid, string[]> permissions
    )
    {
        using var request = new HttpRequestMessage(new HttpMethod(endpoint.Method), endpoint.Url);
        if (endpoint.ContentType?.StartsWith("multipart/", StringComparison.OrdinalIgnoreCase) == true)
            request.Content = new MultipartFormDataContent { { new StringContent("x"), "matrix" } };
        else if (endpoint.ContentType is not null)
            request.Content = new StringContent("{}", Encoding.UTF8, endpoint.ContentType);
        else if (endpoint.Method is not ("GET" or "HEAD" or "DELETE" or "OPTIONS"))
            request.Content = new StringContent("{}", Encoding.UTF8, "application/json");

        if (actor is not null)
        {
            var user = Guid.NewGuid();
            permissions[user] = [.. granted];
            request.Headers.Add(MatrixAuthHandler.ActorHeader, actor.Value.ToString());
            request.Headers.Add(MatrixAuthHandler.UserHeader, user.ToString());
        }

        using var response = await client.SendAsync(request);
        var action = response.Headers.TryGetValues(ActionHeader, out var values) ? values.FirstOrDefault() : null;
        return ((int)response.StatusCode, action);
    }

    private static async Task<WebApplication> StartAsync(
        Assembly apiAssembly,
        PlatformAuthorizationMatrixOptions options,
        ConcurrentDictionary<Guid, string[]> permissions,
        ConcurrentBag<string> unknownPolicies
    )
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();

        builder
            .Services.AddAuthentication(MatrixAuthHandler.Scheme)
            .AddScheme<AuthenticationSchemeOptions, MatrixAuthHandler>(MatrixAuthHandler.Scheme, _ => { });
        builder.Services.AddAuthorization();
        builder.Services.AddSingleton<IAuthorizationPolicyProvider>(sp => new MatrixPolicyProvider(
            sp.GetRequiredService<IOptions<AuthorizationOptions>>(),
            unknownPolicies
        ));

        // Fuente de permisos real (proyección) con el «pasa todo» del operador en Enforce.
        builder.Services.AddSingleton<IPlatformBypassModeSource, EnforceBypassSource>();
        builder.Services.AddSingleton<IUserPermissionsProjectionReader>(new MatrixProjectionReader(permissions));
        builder.Services.AddMemoryCache();
        builder.Services.AddScoped<IUserPermissionsSource, ProjectionPermissionsSource>();

        builder
            .Services.AddControllers(o => o.Filters.Add(new StopBeforeActionFilter()))
            .ConfigureApplicationPartManager(m =>
            {
                m.ApplicationParts.Clear();
                m.ApplicationParts.Add(new AssemblyPart(apiAssembly));
            })
            .AddActorTypeAuthorization();

        builder.Services.AddSingleton<IFilterProvider, UnresolvableFilterProvider>();
        options.ConfigureServices?.Invoke(builder.Services);

        var app = builder.Build();
        app.UseRouting();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapControllers();
        await app.StartAsync();
        return app;
    }

    private static IEnumerable<MatrixEndpoint> PlatformEndpoints(
        WebApplication app,
        PlatformAuthorizationMatrixOptions options
    )
    {
        var sources = app.Services.GetRequiredService<IEnumerable<EndpointDataSource>>();
        foreach (var endpoint in sources.SelectMany(s => s.Endpoints).OfType<RouteEndpoint>())
        {
            var descriptor = endpoint.Metadata.GetMetadata<ControllerActionDescriptor>();
            if (descriptor is null)
                continue;

            var raw = endpoint.RoutePattern.RawText ?? string.Empty;
            var actors = ActorsOf(descriptor);
            var permissions = descriptor
                .ControllerTypeInfo.GetCustomAttributes<HasPermissionAttribute>(inherit: true)
                .Concat(descriptor.MethodInfo.GetCustomAttributes<HasPermissionAttribute>(inherit: true))
                .Select(a => a.Policy![HasPermissionAttribute.PolicyPrefix.Length..])
                .Concat(
                    descriptor
                        .ControllerTypeInfo.GetCustomAttributes<HasPermissionForActorAttribute>(inherit: true)
                        .Concat(
                            descriptor.MethodInfo.GetCustomAttributes<HasPermissionForActorAttribute>(inherit: true)
                        )
                        .Where(a => a.ActorType == ActorType.PlatformAdmin)
                        .Select(a => a.Permission)
                )
                .Concat(options.ExtraPermissions?.Invoke(descriptor) ?? [])
                .Distinct(StringComparer.Ordinal)
                .ToArray();

            var operatorOnly =
                actors is not null && actors.Contains(ActorType.PlatformAdmin) && !actors.Overlaps(OfficeActors);
            var platformRoute = IsPlatformRoute(raw) && (actors is null || actors.Contains(ActorType.PlatformAdmin));
            var platformPermission = permissions.Any(p => p.StartsWith("platform.", StringComparison.Ordinal));
            if (!operatorOnly && !platformRoute && !platformPermission)
                continue;

            var anonymous =
                descriptor.MethodInfo.GetCustomAttributes<AllowAnonymousAttribute>(inherit: true).Any()
                || descriptor.ControllerTypeInfo.GetCustomAttributes<AllowAnonymousAttribute>(inherit: true).Any();

            var methods = endpoint.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? ["GET"];
            var contentType = endpoint.Metadata.GetMetadata<IAcceptsMetadata>()?.ContentTypes.FirstOrDefault();
            var responseTypes = endpoint
                .Metadata.OfType<IProducesResponseTypeMetadata>()
                .Select(m => m.Type)
                .Append(descriptor.MethodInfo.ReturnType)
                .OfType<Type>()
                .ToArray();
            foreach (var method in methods.Take(1))
                yield return new MatrixEndpoint(
                    $"{descriptor.ControllerName}Controller.{descriptor.ActionName}",
                    method,
                    "/" + Url(endpoint.RoutePattern),
                    permissions,
                    operatorOnly,
                    anonymous,
                    contentType,
                    responseTypes
                );
        }
    }

    // NR-02: ninguna respuesta de plataforma lleva identificadores fiscales completos, cuentas bancarias, EFIN ni secretos.
    private static readonly HashSet<string> ForbiddenNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Ssn",
        "SocialSecurityNumber",
        "Itin",
        "Ein",
        "TaxId",
        "TaxIdentifier",
        "TaxIdentificationNumber",
        "Efin",
        "BankAccountNumber",
        "AccountNumber",
        "RoutingNumber",
        "Iban",
        "CardNumber",
        "Cvv",
        "Cvc",
        "ClientSecret",
        "ApiKey",
        "SecretKey",
        "PrivateKey",
    };

    private static IEnumerable<string> ForbiddenProperties(IEnumerable<Type> roots)
    {
        var seen = new HashSet<Type>();
        var pending = new Stack<(Type Type, string Path)>(roots.Select(t => (t, t.Name)));
        while (pending.Count > 0)
        {
            var (type, path) = pending.Pop();
            if (!seen.Add(type) || type.IsPrimitive || type.IsEnum || type == typeof(string))
                continue;
            // Task<ActionResult<T>>, PagedResult<T>, listas: se revisan sus argumentos genéricos.
            foreach (var argument in type.IsArray ? [type.GetElementType()!] : type.GetGenericArguments())
                pending.Push((argument, path));
            var ns = type.Namespace ?? string.Empty;
            if (
                !ns.StartsWith("TaxVision", StringComparison.Ordinal)
                && !ns.StartsWith("BuildingBlocks", StringComparison.Ordinal)
            )
                continue;
            foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                if (ForbiddenNames.Contains(property.Name))
                    yield return $"{path}.{property.Name}";
                pending.Push((property.PropertyType, $"{path}.{property.Name}"));
            }
        }
    }

    private static HashSet<ActorType>? ActorsOf(ControllerActionDescriptor descriptor)
    {
        var declared =
            descriptor.MethodInfo.GetCustomAttribute<AllowActorTypesAttribute>(inherit: true)
            ?? descriptor.ControllerTypeInfo.GetCustomAttribute<AllowActorTypesAttribute>(inherit: true);
        return declared?.ActorTypes.ToHashSet();
    }

    private static bool IsPlatformRoute(string route)
    {
        var segments = route.Trim('~', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length > 0 && segments[0].Equals("internal", StringComparison.OrdinalIgnoreCase))
            return false;
        return segments.Any(s =>
            s.Equals("admin", StringComparison.OrdinalIgnoreCase)
            || s.Equals("platform", StringComparison.OrdinalIgnoreCase)
        );
    }

    // Rellena cada parámetro con un valor que cumple su restricción.
    private static string Url(RoutePattern pattern) =>
        string.Join(
            '/',
            pattern.PathSegments.Select(segment =>
                string.Concat(
                    segment.Parts.Select(part =>
                        part switch
                        {
                            RoutePatternLiteralPart literal => literal.Content,
                            RoutePatternSeparatorPart separator => separator.Content,
                            RoutePatternParameterPart parameter => ValueFor(parameter),
                            _ => "x",
                        }
                    )
                )
            )
        );

    private static string ValueFor(RoutePatternParameterPart parameter)
    {
        var constraints = string.Join(
            ",",
            parameter.ParameterPolicies.Select(p => p.Content ?? p.ParameterPolicy?.GetType().Name ?? string.Empty)
        );
        if (constraints.Contains("guid", StringComparison.OrdinalIgnoreCase))
            return "6f9619ff-8b86-d011-b42d-00c04fc964ff";
        if (
            constraints.Contains("int", StringComparison.OrdinalIgnoreCase)
            || constraints.Contains("long", StringComparison.OrdinalIgnoreCase)
            || constraints.Contains("min", StringComparison.OrdinalIgnoreCase)
            || constraints.Contains("range", StringComparison.OrdinalIgnoreCase)
            || constraints.Contains("decimal", StringComparison.OrdinalIgnoreCase)
            || constraints.Contains("double", StringComparison.OrdinalIgnoreCase)
        )
            return "2026";
        if (constraints.Contains("bool", StringComparison.OrdinalIgnoreCase))
            return "true";
        if (constraints.Contains("datetime", StringComparison.OrdinalIgnoreCase))
            return "2026-01-01";
        if (constraints.Contains("alpha", StringComparison.OrdinalIgnoreCase))
            return "abc";
        return "matrix";
    }

    private sealed record MatrixEndpoint(
        string Key,
        string Method,
        string Url,
        IReadOnlyList<string> Permissions,
        bool OperatorOnly,
        bool IsAnonymous,
        string? ContentType,
        IReadOnlyList<Type> ResponseTypes
    );

    /// <summary>Corta antes de crear el controlador: la autorización ya corrió (middleware y filtros).</summary>
    private sealed class StopBeforeActionFilter : IResourceFilter, IOrderedFilter
    {
        public int Order => int.MinValue;

        public void OnResourceExecuting(ResourceExecutingContext context)
        {
            if (context.ActionDescriptor is ControllerActionDescriptor d)
                context.HttpContext.Response.Headers[ActionHeader] = $"{d.ControllerName}Controller.{d.ActionName}";
            context.Result = new StatusCodeResult(Reached);
        }

        public void OnResourceExecuted(ResourceExecutedContext context) { }
    }

    /// <summary>
    /// Filtros de fábrica que piden piezas de infraestructura (p. ej. la idempotencia admin con su base) no se pueden
    /// crear aquí: se sustituyen por uno vacío. Solo puede volver la tabla más estricta (nunca esconde un 403).
    /// </summary>
    private sealed class UnresolvableFilterProvider : IFilterProvider
    {
        public int Order => -2000;

        public void OnProvidersExecuting(FilterProviderContext context)
        {
            var services = context.ActionContext.HttpContext.RequestServices;
            foreach (var item in context.Results)
            {
                if (item.Filter is not null || item.Descriptor.Filter is not IFilterFactory factory)
                    continue;
                try
                {
                    item.Filter = factory.CreateInstance(services);
                    item.IsReusable = factory.IsReusable;
                }
                catch (InvalidOperationException)
                {
                    item.Filter = new EmptyFilter();
                    item.IsReusable = true;
                }
            }
        }

        public void OnProvidersExecuted(FilterProviderContext context) { }
    }

    private sealed class EmptyFilter : IFilterMetadata;

    private sealed class EnforceBypassSource : IPlatformBypassModeSource
    {
        public string? ReadRaw() => """{"version":1,"globalMode":"Enforce"}""";
    }

    private sealed class MatrixProjectionReader(ConcurrentDictionary<Guid, string[]> permissions)
        : IUserPermissionsProjectionReader
    {
        public Task<UserPermissionsSnapshot?> GetSnapshotAsync(
            Guid tenantId,
            Guid userId,
            CancellationToken ct = default
        ) =>
            Task.FromResult<UserPermissionsSnapshot?>(
                permissions.TryGetValue(userId, out var granted) ? new UserPermissionsSnapshot(1, granted) : null
            );
    }

    /// <summary>perm: → la policy real; las demás, las del servicio; una sin registrar se niega y se reporta.</summary>
    private sealed class MatrixPolicyProvider(IOptions<AuthorizationOptions> options, ConcurrentBag<string> unknown)
        : IAuthorizationPolicyProvider
    {
        private readonly PermissionPolicyProvider _inner = new(options);

        public Task<AuthorizationPolicy> GetDefaultPolicyAsync() => _inner.GetDefaultPolicyAsync();

        public Task<AuthorizationPolicy?> GetFallbackPolicyAsync() => _inner.GetFallbackPolicyAsync();

        public async Task<AuthorizationPolicy?> GetPolicyAsync(string policyName)
        {
            var policy = await _inner.GetPolicyAsync(policyName);
            if (policy is not null)
                return policy;
            unknown.Add(policyName);
            return new AuthorizationPolicyBuilder().RequireAssertion(_ => false).Build();
        }
    }

    private sealed class MatrixAuthHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder
    ) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        public new const string Scheme = "Matrix";
        public const string ActorHeader = "X-Matrix-Actor";
        public const string UserHeader = "X-Matrix-User";

        private static readonly Guid Tenant = Guid.Parse("0a6f3c1e-1111-4c55-9e43-5d2f6b7a0c01");

        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (!Request.Headers.TryGetValue(ActorHeader, out var actor))
                return Task.FromResult(AuthenticateResult.NoResult());

            var claims = new List<Claim>
            {
                new(ClaimNames.ActorType, actor.ToString()),
                new("sub", Request.Headers[UserHeader].ToString()),
                new(ClaimNames.TenantId, Tenant.ToString()),
                new("perm_v", "1"),
                new(ClaimNames.ReauthenticatedAt, DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString()),
            };
            var principal = new ClaimsPrincipal(new ClaimsIdentity(claims, Scheme));
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(principal, Scheme)));
        }
    }
}
