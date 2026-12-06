using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Results;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.Extensions.Options;
using TaxVision.CloudStorage.Infrastructure.Persistence.Idempotency;

namespace TaxVision.CloudStorage.Api.Idempotency;

/// <summary>
/// Respeta <c>Idempotency-Key</c> solo si viene: misma clave, ruta y cuerpo devuelven la respuesta guardada sin
/// volver a correr la acción; misma clave con otra ruta o cuerpo responde 409 <c>Idempotency.Conflict</c>.
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class AdminIdempotentAttribute : Attribute, IFilterFactory
{
    public bool IsReusable => false;

    public IFilterMetadata CreateInstance(IServiceProvider serviceProvider) =>
        new AdminIdempotencyFilter(
            serviceProvider.GetRequiredService<IAdminIdempotencyStore>(),
            serviceProvider.GetService<TimeProvider>() ?? TimeProvider.System,
            serviceProvider.GetRequiredService<IOptions<JsonOptions>>().Value.JsonSerializerOptions
        );
}

public sealed class AdminIdempotencyFilter(IAdminIdempotencyStore store, TimeProvider time, JsonSerializerOptions json)
    : IAsyncActionFilter
{
    public const string HeaderName = "Idempotency-Key";

    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        var http = context.HttpContext;
        var key = http.Request.Headers[HeaderName].ToString().Trim();
        // Sin clave (o sin operador) la llamada funciona como siempre.
        if (key.Length == 0 || !http.User.TryGetUserId(out var operatorUserId))
        {
            await next();
            return;
        }

        if (key.Length > AdminIdempotencyKey.MaxKeyLength)
        {
            context.Result = Fail(
                StatusCodes.Status400BadRequest,
                "Idempotency.InvalidKey",
                $"Idempotency-Key must be at most {AdminIdempotencyKey.MaxKeyLength} characters."
            );
            return;
        }

        var route = $"{http.Request.Method} {http.Request.Path.Value}";
        if (route.Length > AdminIdempotencyKey.MaxRouteLength)
            route = route[..AdminIdempotencyKey.MaxRouteLength];
        var bodyHash = BodyHash(context);
        var ct = http.RequestAborted;

        var existing = await store.FindAsync(operatorUserId, key, ct);
        if (existing is not null && existing.IsExpired(time.GetUtcNow().UtcDateTime))
        {
            await store.ReleaseAsync(existing.Id, ct);
            existing = null;
        }

        if (existing is not null)
        {
            context.Result = Replay(existing, route, bodyHash);
            return;
        }

        var claim = AdminIdempotencyKey.Begin(operatorUserId, key, route, bodyHash, time.GetUtcNow().UtcDateTime);
        if (!await store.TryClaimAsync(claim, ct))
        {
            context.Result = InProgress();
            return;
        }

        ActionExecutedContext executed;
        try
        {
            executed = await next();
        }
        catch
        {
            await store.ReleaseAsync(claim.Id, CancellationToken.None);
            throw;
        }

        // Solo se guarda el éxito: un fallo no tuvo efecto y el reintento vuelve a correr.
        if (executed.Exception is null && TryCapture(executed.Result, out var status, out var body))
            await store.CompleteAsync(claim.Id, status, body, time.GetUtcNow().UtcDateTime, CancellationToken.None);
        else
            await store.ReleaseAsync(claim.Id, CancellationToken.None);
    }

    private static IActionResult Replay(AdminIdempotencyKey existing, string route, string bodyHash)
    {
        if (!existing.Matches(route, bodyHash))
            return Fail(
                StatusCodes.Status409Conflict,
                "Idempotency.Conflict",
                "This Idempotency-Key was already used with a different request."
            );
        if (!existing.IsCompleted)
            return InProgress();

        var status = existing.ResponseStatusCode ?? StatusCodes.Status200OK;
        return existing.ResponseJson is null
            ? new StatusCodeResult(status)
            : new ContentResult
            {
                StatusCode = status,
                Content = existing.ResponseJson,
                ContentType = "application/json; charset=utf-8",
            };
    }

    private static ObjectResult InProgress() =>
        Fail(
            StatusCodes.Status409Conflict,
            "Idempotency.InProgress",
            "A request with this Idempotency-Key is still in progress."
        );

    private static ObjectResult Fail(int status, string code, string message) =>
        new(new Error(code, message)) { StatusCode = status };

    private bool TryCapture(IActionResult? result, out int status, out string? body)
    {
        body = null;
        status = 0;
        switch (result)
        {
            case ObjectResult objectResult:
                status = objectResult.StatusCode ?? StatusCodes.Status200OK;
                if (objectResult.Value is { } value)
                    body = JsonSerializer.Serialize(value, value.GetType(), json);
                break;
            case IStatusCodeActionResult statusResult:
                status = statusResult.StatusCode ?? StatusCodes.Status200OK;
                break;
            default:
                return false;
        }

        return status is >= 200 and < 300;
    }

    // Hash del cuerpo ya enlazado (parámetros [FromBody]), estable ante espacios u orden de propiedades.
    private string BodyHash(ActionExecutingContext context)
    {
        var builder = new StringBuilder();
        foreach (var parameter in context.ActionDescriptor.Parameters.OrderBy(p => p.Name, StringComparer.Ordinal))
        {
            if (!IsBody(parameter))
                continue;
            context.ActionArguments.TryGetValue(parameter.Name, out var value);
            builder
                .Append(parameter.Name)
                .Append('=')
                .Append(JsonSerializer.Serialize(value, parameter.ParameterType, json))
                .Append('\n');
        }

        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(builder.ToString()))).ToLowerInvariant();
    }

    private static bool IsBody(ParameterDescriptor parameter) =>
        parameter.BindingInfo?.BindingSource == BindingSource.Body;
}
