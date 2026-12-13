using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Wolverine;

namespace BuildingBlocks.Web.Platform;

/// <summary>
/// PC-15: un 403 a un operador de plataforma queda como "Denied" en la auditoría de plataforma. Opcional: solo
/// corre en los servicios que llaman a <see cref="PlatformOperatorDenialAuditExtensions.UsePlatformOperatorDenialAudit"/>.
/// Guarda la plantilla de la ruta, nunca sus valores ni el cuerpo.
/// </summary>
public sealed class PlatformOperatorDenialAuditMiddleware(
    RequestDelegate next,
    string sourceService,
    ILogger<PlatformOperatorDenialAuditMiddleware> logger
)
{
    public const string Action = "platform.request_denied";
    public const string ResourceType = "Endpoint";
    private const int ResourceIdMaxLength = 128;

    public async Task InvokeAsync(HttpContext context)
    {
        await next(context);
        if (context.Response.StatusCode != StatusCodes.Status403Forbidden)
            return;
        // Null si quien llama no es operador o la auditoría del servicio está apagada.
        var stamp = context.GetPlatformOperatorStamp();
        if (stamp is null)
            return;

        var record = PlatformOperatorAudit.BuildFor(
            stamp,
            sourceService,
            new PlatformOperatorAction(Action, ResourceType, Describe(context))
            {
                Outcome = PlatformOperatorActionOutcomes.Denied,
                TargetTenantId = TargetTenant(context),
            }
        );
        if (record.IsFailure || record.Value is null)
            return;
        try
        {
            await context.RequestServices.GetRequiredService<IMessageBus>().PublishAsync(record.Value);
        }
        catch (Exception ex)
        {
            // La respuesta ya salió: un fallo del registro no la cambia.
            logger.LogWarning(ex, "Platform audit: the operator denial could not be recorded.");
        }
    }

    private static string Describe(HttpContext context)
    {
        var template = (context.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText ?? "unmatched";
        var value = $"{context.Request.Method} {template}";
        return value.Length <= ResourceIdMaxLength ? value : value[..ResourceIdMaxLength];
    }

    private static Guid? TargetTenant(HttpContext context) =>
        context.Request.RouteValues.TryGetValue("tenantId", out var value)
        && Guid.TryParse(value?.ToString(), out var tenantId)
            ? tenantId
            : null;
}

public static class PlatformOperatorDenialAuditExtensions
{
    /// <summary>Va después de la autenticación y antes de <c>UseAuthorization</c>, para ver los 403 de las dos capas.</summary>
    public static IApplicationBuilder UsePlatformOperatorDenialAudit(
        this IApplicationBuilder app,
        string sourceService
    ) => app.UseMiddleware<PlatformOperatorDenialAuditMiddleware>(sourceService);
}
