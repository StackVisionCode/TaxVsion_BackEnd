using System.Security.Cryptography;
using System.Text.Json;
using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Results;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.Extensions.Options;
using TaxVision.Subscription.Application.Admin.Idempotency;
using TaxVision.Subscription.Domain.Admin;

namespace TaxVision.Subscription.Api.Idempotency;

/// <summary>
/// Idempotency-Key opcional en un POST de dinero del panel. Sin cabecera la llamada sigue como hoy. Con cabecera:
/// mismo cuerpo devuelve la respuesta guardada sin repetir el efecto; otro cuerpo responde 409
/// <c>Idempotency.Conflict</c>. La clave es por operador y ruta y vive 24 h; solo se guardan respuestas 2xx, un fallo
/// libera la clave para reintentar.
/// </summary>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false)]
public sealed class AdminIdempotentAttribute : Attribute, IAsyncResourceFilter
{
    public const string HeaderName = "Idempotency-Key";
    public const string ReplayedHeaderName = "Idempotent-Replayed";

    public async Task OnResourceExecutionAsync(ResourceExecutingContext context, ResourceExecutionDelegate next)
    {
        var http = context.HttpContext;
        var key = http.Request.Headers[HeaderName].ToString().Trim();
        if (key.Length == 0)
        {
            await next();
            return;
        }

        if (!http.User.TryGetUserId(out var operatorUserId))
        {
            context.Result = Rejected(AdminIdempotencyErrors.MissingOperator);
            return;
        }

        var route = $"{http.Request.Method} {http.Request.PathBase}{http.Request.Path}".ToLowerInvariant();
        var bodyHash = await HashBodyAsync(http.Request, http.RequestAborted);
        var scopes = http.RequestServices.GetRequiredService<IServiceScopeFactory>();

        var decision = await WithGuard(
            scopes,
            g => g.BeginAsync(operatorUserId, route, key, bodyHash, http.RequestAborted)
        );
        switch (decision.Outcome)
        {
            case AdminIdempotencyOutcome.Rejected:
                context.Result = Rejected(decision.Error!);
                return;
            case AdminIdempotencyOutcome.Replay:
                http.Response.Headers[ReplayedHeaderName] = "true";
                context.Result = Replay(decision.StatusCode!.Value, decision.ResponseBody);
                return;
        }

        ResourceExecutedContext executed;
        try
        {
            executed = await next();
        }
        catch
        {
            await WithGuard(scopes, g => g.ReleaseAsync(operatorUserId, route, key, CancellationToken.None));
            throw;
        }

        var response = executed.Exception is null || executed.ExceptionHandled ? Capture(executed.Result, http) : null;
        if (response is { Status: >= 200 and < 300 })
            await WithGuard(
                scopes,
                g =>
                    g.CompleteAsync(
                        operatorUserId,
                        route,
                        key,
                        response.Value.Status,
                        response.Value.Body,
                        CancellationToken.None
                    )
            );
        else
            await WithGuard(scopes, g => g.ReleaseAsync(operatorUserId, route, key, CancellationToken.None));
    }

    private static async Task<string> HashBodyAsync(HttpRequest request, CancellationToken ct)
    {
        // El cuerpo queda en búfer para que el model binding lo lea después.
        request.EnableBuffering();
        var hash = await SHA256.HashDataAsync(request.Body, ct);
        request.Body.Position = 0;
        return Convert.ToHexString(hash);
    }

    // Cada paso en su propio alcance: no comparte el DbContext del comando.
    private static async Task<T> WithGuard<T>(IServiceScopeFactory scopes, Func<AdminIdempotencyGuard, Task<T>> step)
    {
        await using var scope = scopes.CreateAsyncScope();
        return await step(scope.ServiceProvider.GetRequiredService<AdminIdempotencyGuard>());
    }

    private static async Task WithGuard(IServiceScopeFactory scopes, Func<AdminIdempotencyGuard, Task> step)
    {
        await using var scope = scopes.CreateAsyncScope();
        await step(scope.ServiceProvider.GetRequiredService<AdminIdempotencyGuard>());
    }

    private static (int Status, string? Body)? Capture(IActionResult? result, HttpContext http)
    {
        switch (result)
        {
            case ObjectResult objectResult:
                var options =
                    http.RequestServices.GetService<IOptions<JsonOptions>>()?.Value.JsonSerializerOptions
                    ?? JsonSerializerOptions.Web;
                var type = objectResult.DeclaredType ?? objectResult.Value?.GetType() ?? typeof(object);
                return (
                    objectResult.StatusCode ?? StatusCodes.Status200OK,
                    JsonSerializer.Serialize(objectResult.Value, type, options)
                );
            case IStatusCodeActionResult statusResult:
                return (statusResult.StatusCode ?? StatusCodes.Status200OK, null);
            default:
                return null;
        }
    }

    private static IActionResult Replay(int status, string? body) =>
        body is null
            ? new StatusCodeResult(status)
            : new ContentResult
            {
                StatusCode = status,
                Content = body,
                ContentType = "application/json; charset=utf-8",
            };

    private static ObjectResult Rejected(Error error) =>
        new(error)
        {
            StatusCode = error.Code switch
            {
                "Idempotency.Conflict" or "Idempotency.InProgress" => StatusCodes.Status409Conflict,
                "Idempotency.MissingOperator" => StatusCodes.Status401Unauthorized,
                _ => StatusCodes.Status400BadRequest,
            },
        };
}
