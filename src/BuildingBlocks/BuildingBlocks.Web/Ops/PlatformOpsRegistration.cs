using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Infrastructure.Ops;
using BuildingBlocks.Infrastructure.Redis;
using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Platform.Ops;
using BuildingBlocks.Results;
using BuildingBlocks.Web.RateLimiting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using HttpResults = Microsoft.AspNetCore.Http.Results;

namespace BuildingBlocks.Web.Ops;

/// <summary>
/// V2-F8-L01, opt-in: <c>AddPlatformOps</c> registra el registrador de corridas de jobs (Redis, 30 días) y el estado
/// de la mensajería; <c>MapPlatformOps</c> publica <c>internal/ops/messaging</c> y el reintento/descarte de la cola de
/// errores, solo con token de servicio. Un servicio que no lo llama queda igual que hoy.
/// </summary>
public static class PlatformOpsRegistration
{
    public static IServiceCollection AddPlatformOps(
        this IServiceCollection services,
        IConfiguration configuration,
        string serviceName
    )
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(serviceName);

        services
            .AddOptions<PlatformOpsOptions>()
            .Bind(configuration.GetSection(PlatformOpsOptions.SectionName))
            .PostConfigure(o =>
            {
                if (string.IsNullOrWhiteSpace(o.ServiceName))
                    o.ServiceName = serviceName;
            });
        services.Configure<PlatformAuditOptions>(configuration.GetSection(PlatformAuditOptions.SectionName));

        // La misma conexión de Redis del servicio; si aún no la registró, se registra con su cadena.
        if (!services.Any(d => d.ServiceType == typeof(StackExchange.Redis.IConnectionMultiplexer)))
            services.AddTaxVisionRedis(ResolveRedis(services, configuration, serviceName));
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<IJobRunStore, RedisJobRunStore>();
        services.TryAddSingleton<IJobRunRecorder>(sp => new JobRunRecorder(
            sp.GetRequiredService<IOptions<PlatformOpsOptions>>().Value.ServiceName,
            sp.GetRequiredService<IJobRunStore>(),
            sp.GetRequiredService<TimeProvider>(),
            sp.GetRequiredService<ILogger<JobRunRecorder>>()
        ));
        services.TryAddScoped<IMessagingStatusReader, WolverineMessagingStatusReader>();
        services.TryAddScoped<IDeadLetterOperator, WolverineDeadLetterOperator>();
        return services;
    }

    /// <summary>
    /// Cadena vacía o en blanco cuenta como ausente. Sin Redis solo Development cae a localhost; en otro entorno
    /// falla al arrancar con un mensaje claro.
    /// </summary>
    private static string ResolveRedis(IServiceCollection services, IConfiguration configuration, string serviceName)
    {
        var connection = configuration.GetConnectionString("Redis");
        if (!string.IsNullOrWhiteSpace(connection))
            return connection;

        var environment = EnvironmentOf(services, configuration);
        if (string.Equals(environment, Environments.Development, StringComparison.OrdinalIgnoreCase))
            return "localhost:6379";

        throw new InvalidOperationException(
            $"Platform ops for service '{serviceName}' need Redis: ConnectionStrings:Redis is missing or blank "
                + $"in environment '{environment}'. Set it (only Development falls back to localhost:6379)."
        );
    }

    // El entorno del host ya está en los servicios; si no, el de la configuración; si no, Production.
    private static string EnvironmentOf(IServiceCollection services, IConfiguration configuration) =>
        services.LastOrDefault(d => d.ServiceType == typeof(IHostEnvironment))?.ImplementationInstance
            is IHostEnvironment host
            ? host.EnvironmentName
        : configuration[HostDefaults.EnvironmentKey] is { Length: > 0 } fromConfig ? fromConfig
        : Environments.Production;

    public static RouteGroupBuilder MapPlatformOps(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints
            .MapGroup(PlatformOpsRoutes.Messaging)
            .RequireAuthorization(policy =>
                policy.RequireAuthenticatedUser().RequireClaim(ClaimNames.ActorType, nameof(ActorType.Service))
            )
            .WithMetadata(new RateLimitExemptAttribute("M2M ServiceOnly: estado de mensajería para el Gateway."));

        group.MapGet(
            string.Empty,
            async (IMessagingStatusReader reader, CancellationToken ct) => HttpResults.Ok(await reader.ReadAsync(ct))
        );
        group.MapPost(
            "dead-letters/{id:guid}/" + PlatformOpsRoutes.Replay,
            async (Guid id, DeadLetterActionRequest request, IDeadLetterOperator op, CancellationToken ct) =>
                ToHttp(await op.ReplayAsync(id, request, ct))
        );
        group.MapPost(
            "dead-letters/{id:guid}/" + PlatformOpsRoutes.Discard,
            async (Guid id, DeadLetterActionRequest request, IDeadLetterOperator op, CancellationToken ct) =>
                ToHttp(await op.DiscardAsync(id, request, ct))
        );
        return group;
    }

    private static IResult ToHttp(Result<DeadLetterActionResponse> result) =>
        result.IsSuccess ? HttpResults.Ok(result.Value)
        : result.Error.Code == PlatformOpsErrors.DeadLetterNotFound.Code
            ? HttpResults.Json(result.Error, statusCode: StatusCodes.Status404NotFound)
        : HttpResults.Json(result.Error, statusCode: StatusCodes.Status400BadRequest);
}
