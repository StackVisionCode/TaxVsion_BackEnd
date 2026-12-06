using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Authorization;
using BuildingBlocks.Common;
using BuildingBlocks.Infrastructure.Ops;
using BuildingBlocks.Infrastructure.Redis;
using BuildingBlocks.Infrastructure.Security;
using BuildingBlocks.Platform.OperatorAudit;
using BuildingBlocks.Platform.Ops;
using BuildingBlocks.Results;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using HttpResults = Microsoft.AspNetCore.Http.Results;

namespace TaxVision.Gateway.PlatformSystem;

/// <summary>
/// V2-F8-L03: <c>/platform/system/health|jobs|messaging</c> agregan el estado de todos los servicios (solo metadatos)
/// y <c>/platform/system/messaging/{service}/dead-letters/{id}/replay|discard</c> reintenta o descarta en el servicio
/// dueño, que audita la acción. Lecturas: <c>platform.system.health.read</c> (o token de servicio, para el monitor de
/// alertas); escrituras: <c>platform.operations.repair</c> con motivo y reautenticación. El permiso se pregunta a Auth.
/// </summary>
public static class PlatformSystemEndpoints
{
    public const string Prefix = "/platform/system";

    public static readonly Error PermissionRequired = new(
        "Platform.PermissionRequired",
        "You don't have permission for this action."
    );

    public static readonly Error PermissionCheckUnavailable = new(
        "Platform.PermissionCheckUnavailable",
        "Permissions can't be verified right now. Try again in a moment."
    );

    public static readonly Error ReauthenticationRequired = new(
        "Auth.ReauthenticationRequired",
        "Please confirm your password to continue."
    );

    public static readonly Error ServiceNotFound = new("Platform.ServiceNotFound", "The service is not known.");

    public static IServiceCollection AddPlatformSystem(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<PlatformSystemOptions>(configuration.GetSection(PlatformSystemOptions.SectionName));
        services.TryAddSingleton<PlatformServiceDirectory>();
        services.AddHttpClient(
            GatewayServiceTokenAcquirer.HttpClientName,
            (sp, client) =>
            {
                client.BaseAddress = sp.GetRequiredService<PlatformServiceDirectory>().AuthAddress();
                client.Timeout = TimeSpan.FromSeconds(5);
            }
        );
        services.AddHttpClient(
            PlatformServicesClient.HttpClientName,
            (sp, client) =>
                client.Timeout = TimeSpan.FromSeconds(
                    Math.Max(1, sp.GetRequiredService<IOptions<PlatformSystemOptions>>().Value.ServiceTimeoutSeconds)
                )
        );
        services.TryAddSingleton<IServiceTokenAcquirer, GatewayServiceTokenAcquirer>();
        services.TryAddSingleton<IPlatformPermissionChecker, AuthPlatformPermissionChecker>();
        services.TryAddSingleton<PlatformServicesClient>();

        // Las corridas de jobs las escriben los servicios en el mismo Redis (V2-F8-L01).
        services.AddTaxVisionRedis(configuration.GetConnectionString("Redis") ?? "localhost:6379");
        services.TryAddSingleton<IJobRunStore, RedisJobRunStore>();
        return services;
    }

    public static RouteGroupBuilder MapPlatformSystem(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup(Prefix).RequireAuthorization();

        group.MapGet("health", HealthAsync).AddEndpointFilter(ReadFilter);
        group.MapGet("jobs", JobsAsync).AddEndpointFilter(ReadFilter);
        group.MapGet("messaging", MessagingAsync).AddEndpointFilter(ReadFilter);
        group
            .MapPost(
                "messaging/{service}/dead-letters/{id:guid}/" + PlatformOpsRoutes.Replay,
                (string service, Guid id, DeadLetterActionBody body, HttpContext http, CancellationToken ct) =>
                    ActAsync(service, id, PlatformOpsRoutes.Replay, body, http, ct)
            )
            .AddEndpointFilter(RepairFilter);
        group
            .MapPost(
                "messaging/{service}/dead-letters/{id:guid}/" + PlatformOpsRoutes.Discard,
                (string service, Guid id, DeadLetterActionBody body, HttpContext http, CancellationToken ct) =>
                    ActAsync(service, id, PlatformOpsRoutes.Discard, body, http, ct)
            )
            .AddEndpointFilter(RepairFilter);
        return group;
    }

    private static async Task<IResult> HealthAsync(
        PlatformServiceDirectory directory,
        PlatformServicesClient client,
        CancellationToken ct
    )
    {
        var checks = directory.All().Select(s => client.GetHealthAsync(s.Key, s.Value, ct));
        return HttpResults.Ok(new SystemHealthResponse(DateTimeOffset.UtcNow, await Task.WhenAll(checks)));
    }

    private static async Task<IResult> JobsAsync(IJobRunStore store, ILoggerFactory loggers, CancellationToken ct)
    {
        try
        {
            return HttpResults.Ok(new SystemJobsResponse(DateTimeOffset.UtcNow, true, await store.ListAsync(ct)));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            loggers
                .CreateLogger(typeof(PlatformSystemEndpoints))
                .LogWarning(ex, "Job runs could not be read from Redis.");
            return HttpResults.Ok(new SystemJobsResponse(DateTimeOffset.UtcNow, false, []));
        }
    }

    private static async Task<IResult> MessagingAsync(
        PlatformServiceDirectory directory,
        PlatformServicesClient client,
        CancellationToken ct
    )
    {
        var reads = directory.WithMessaging().Select(s => client.GetMessagingAsync(s.Key, s.Value, ct));
        return HttpResults.Ok(new SystemMessagingResponse(DateTimeOffset.UtcNow, await Task.WhenAll(reads)));
    }

    private static async Task<IResult> ActAsync(
        string service,
        Guid id,
        string action,
        DeadLetterActionBody body,
        HttpContext http,
        CancellationToken ct
    )
    {
        var reason = PlatformReason.Create(body.Reason);
        if (reason.IsFailure)
            return HttpResults.Json(reason.Error, statusCode: StatusCodes.Status400BadRequest);

        var address = http.RequestServices.GetRequiredService<PlatformServiceDirectory>().Find(service);
        if (address is null)
            return HttpResults.Json(ServiceNotFound, statusCode: StatusCodes.Status404NotFound);

        http.User.TryGetUserId(out var operatorUserId);
        var correlation = http.RequestServices.GetService<ICorrelationContext>()?.CorrelationId;
        var (status, content) = await http
            .RequestServices.GetRequiredService<PlatformServicesClient>()
            .ActOnDeadLetterAsync(
                address,
                id,
                action,
                new DeadLetterActionRequest(
                    reason.Value.Value,
                    operatorUserId,
                    http.Connection.RemoteIpAddress?.ToString(),
                    string.IsNullOrEmpty(correlation) ? http.TraceIdentifier : correlation
                ),
                ct
            );
        return HttpResults.Content(content, "application/json", statusCode: status);
    }

    // Lecturas: token de servicio (monitor de alertas) u operador con platform.system.health.read.
    private static ValueTask<object?> ReadFilter(
        EndpointFilterInvocationContext context,
        EndpointFilterDelegate next
    ) =>
        context.HttpContext.User.GetActorType() == ActorType.Service
            ? next(context)
            : RequireOperatorAsync(context, next, PlatformPermissions.SystemHealthRead, recentSignIn: false);

    private static ValueTask<object?> RepairFilter(
        EndpointFilterInvocationContext context,
        EndpointFilterDelegate next
    ) => RequireOperatorAsync(context, next, PlatformPermissions.OperationsRepair, recentSignIn: true);

    private static async ValueTask<object?> RequireOperatorAsync(
        EndpointFilterInvocationContext context,
        EndpointFilterDelegate next,
        string permission,
        bool recentSignIn
    )
    {
        var http = context.HttpContext;
        var user = http.User;
        if (!user.IsPlatformAdmin() || !user.TryGetUserId(out var operatorUserId))
            return HttpResults.Json(PermissionRequired, statusCode: StatusCodes.Status403Forbidden);

        var check = await http
            .RequestServices.GetRequiredService<IPlatformPermissionChecker>()
            .CheckAsync(operatorUserId, user.GetPermissionsVersion(), permission, http.RequestAborted);
        if (check == PermissionCheck.Unavailable)
            return HttpResults.Json(PermissionCheckUnavailable, statusCode: StatusCodes.Status503ServiceUnavailable);
        if (check == PermissionCheck.Denied)
            return HttpResults.Json(PermissionRequired, statusCode: StatusCodes.Status403Forbidden);

        if (recentSignIn && !SignedInRecently(http))
        {
            var maxAge = TimeSpan.FromMinutes(
                http.RequestServices.GetRequiredService<IOptions<PlatformSystemOptions>>().Value.ReauthenticationMinutes
            );
            http.Response.Headers.WWWAuthenticate =
                $"Bearer error=\"insufficient_user_authentication\", error_description=\"A recent sign-in is required\", max_age={(int)maxAge.TotalSeconds}";
            return HttpResults.Json(ReauthenticationRequired, statusCode: StatusCodes.Status401Unauthorized);
        }

        return await next(context);
    }

    private static bool SignedInRecently(HttpContext http)
    {
        var minutes = http
            .RequestServices.GetRequiredService<IOptions<PlatformSystemOptions>>()
            .Value.ReauthenticationMinutes;
        return http.User.TryGetReauthenticatedAt(out var at)
            && DateTimeOffset.UtcNow - at <= TimeSpan.FromMinutes(minutes);
    }
}
