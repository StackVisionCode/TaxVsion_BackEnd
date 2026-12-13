using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Authorization;
using BuildingBlocks.Results;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.Platform;
using BuildingBlocks.Web.RateLimiting;
using BuildingBlocks.Web.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaxVision.Sms.Application.Platform;
using TaxVision.Sms.Application.Platform.Providers;
using TaxVision.Sms.Domain.Providers;
using Wolverine;

namespace TaxVision.Sms.Api.Controllers;

/// <summary>
/// V2-F8-L08: SMS de sistema y por oficina para la consola de plataforma (NEW-SMS-01/02). Solo conteos: envíos por
/// estado y origen, cobrados al Wallet, segmentos y coste, y bajas vigentes. Nunca números, textos ni clientes.
/// También las tarifas por segmento con las que se estima el coste.
/// </summary>
[ApiController]
// Bajo /sms: el Gateway solo enruta ese prefijo.
[Route("sms/admin")]
[Authorize]
[AllowActorTypes(ActorType.PlatformAdmin)]
public sealed class SmsAdminController(IMessageBus bus) : ControllerBase
{
    /// <summary>Totales y oficinas ordenadas por envíos en la ventana.</summary>
    [HttpGet("usage")]
    [HasPermission(PlatformPermissions.UsageGlobalRead)]
    [RateLimit("sms.h.read")]
    [ProducesResponseType<SmsPlatformSummary>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetUsage(
        [FromQuery] int sinceDays = 30,
        [FromQuery] int top = 50,
        CancellationToken ct = default
    ) => Ok(await bus.InvokeAsync<SmsPlatformSummary>(new GetSmsPlatformSummaryQuery(sinceDays, top), ct));

    /// <summary>Resumen de una oficina en la ventana.</summary>
    [HttpGet("tenants/{tenantId:guid}/summary")]
    [HasPermission(PlatformPermissions.TenantsUsageRead)]
    [RateLimit("sms.h.read")]
    [ProducesResponseType<TenantSmsSummary>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetTenantSummary(
        Guid tenantId,
        [FromQuery] int sinceDays = 30,
        CancellationToken ct = default
    ) => Ok(await bus.InvokeAsync<TenantSmsSummary>(new GetTenantSmsSummaryQuery(tenantId, sinceDays), ct));

    /// <summary>Tarifas por segmento en USD: la base "*" y las de cada prefijo de destino.</summary>
    [HttpGet("rates")]
    [HasPermission(PlatformPermissions.ConfigRead)]
    [RateLimit("sms.h.read")]
    [ProducesResponseType<SmsRatesResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetRates(CancellationToken ct) =>
        Ok(await bus.InvokeAsync<SmsRatesResponse>(new GetSmsRatesQuery(), ct));

    /// <summary>Cuerpo del cambio de tarifas: el conjunto completo y el motivo.</summary>
    public sealed record SetSmsRatesRequest(IReadOnlyList<SmsRateInput>? Rates, string? Reason);

    /// <summary>Reemplaza el conjunto de tarifas. Solo afecta a los mensajes que se creen después.</summary>
    [HttpPut("rates")]
    [HasPermission(PlatformPermissions.CostRatesManage)]
    [RequireRecentAuthentication(Minutes = 10)]
    [RateLimit("sms.h.manage")]
    [ProducesResponseType<SmsRatesResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> SetRates(SetSmsRatesRequest request, CancellationToken ct)
    {
        if (!User.TryGetUserId(out var actorUserId))
            return Unauthorized();
        var result = await bus.InvokeAsync<Result<SmsRatesResponse>>(
            new SetSmsRatesCommand(request.Rates, request.Reason, actorUserId, HttpContext.GetPlatformOperatorStamp()),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : BadRequest(result.Error);
    }

    /// <summary>Cuentas de la plataforma y orden de envío. Nunca devuelve un secreto, solo sus últimos 4.</summary>
    [HttpGet("providers")]
    [HasPermission(PlatformPermissions.SmsProvidersManage)]
    [RateLimit("sms.h.read")]
    [ProducesResponseType<SmsProvidersResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetProviders(CancellationToken ct) =>
        Ok(await bus.InvokeAsync<SmsProvidersResponse>(new GetSmsProvidersQuery(), ct));

    /// <summary>Un campo vacío conserva el guardado.</summary>
    public sealed record ConfigureSmsProviderRequest(Dictionary<string, string?>? Values, string? Reason);

    /// <summary>Guarda credenciales. Se prueban con el proveedor antes de guardar.</summary>
    [HttpPut("providers/{code}")]
    [HasPermission(PlatformPermissions.SmsProvidersManage)]
    [RequireRecentAuthentication(Minutes = 10)]
    [RateLimit("sms.h.manage")]
    [ProducesResponseType<SmsProviderAdminResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> ConfigureProvider(
        string code,
        ConfigureSmsProviderRequest request,
        CancellationToken ct
    )
    {
        if (!User.TryGetUserId(out var actorUserId))
            return Unauthorized();
        var result = await bus.InvokeAsync<Result<SmsProviderAdminResponse>>(
            new ConfigureSmsProviderCommand(
                code,
                request.Values ?? [],
                request.Reason,
                actorUserId,
                HttpContext.GetPlatformOperatorStamp()
            ),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : StatusCode(StatusOf(result.Error), result.Error);
    }

    /// <summary>Prueba la cuenta en uso con una consulta de solo lectura: nunca envía un SMS.</summary>
    [HttpPost("providers/{code}/test")]
    [HasPermission(PlatformPermissions.SmsProvidersManage)]
    [RateLimit("sms.h.manage")]
    [ProducesResponseType<SmsProviderConnectionCheck>(StatusCodes.Status200OK)]
    public async Task<IActionResult> TestProvider(string code, CancellationToken ct)
    {
        var result = await bus.InvokeAsync<Result<SmsProviderConnectionCheck>>(
            new TestSmsProviderCommand(code, HttpContext.GetPlatformOperatorStamp()),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : StatusCode(StatusOf(result.Error), result.Error);
    }

    public sealed record SetSmsRoutingRequest(IReadOnlyList<string>? Order, string? Reason);

    /// <summary>Proveedor principal y respaldos, en orden.</summary>
    [HttpPut("routing")]
    [HasPermission(PlatformPermissions.SmsProvidersManage)]
    [RequireRecentAuthentication(Minutes = 10)]
    [RateLimit("sms.h.manage")]
    [ProducesResponseType<SmsProvidersResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> SetRouting(SetSmsRoutingRequest request, CancellationToken ct)
    {
        if (!User.TryGetUserId(out var actorUserId))
            return Unauthorized();
        var result = await bus.InvokeAsync<Result<SmsProvidersResponse>>(
            new SetSmsRoutingCommand(
                request.Order ?? [],
                request.Reason,
                actorUserId,
                HttpContext.GetPlatformOperatorStamp()
            ),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : StatusCode(StatusOf(result.Error), result.Error);
    }

    public sealed record SetSmsCodeSendingRequest(string? CodeSending, string? Reason);

    /// <summary>SharedNumber: un número para todo. SeparateNumber: los códigos salen por el suyo.</summary>
    [HttpPut("code-sending")]
    [HasPermission(PlatformPermissions.SmsProvidersManage)]
    [RequireRecentAuthentication(Minutes = 10)]
    [RateLimit("sms.h.manage")]
    [ProducesResponseType<SmsProvidersResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> SetCodeSending(SetSmsCodeSendingRequest request, CancellationToken ct)
    {
        if (!User.TryGetUserId(out var actorUserId))
            return Unauthorized();
        // Un valor desconocido queda en 0 y lo rechaza el dominio.
        Enum.TryParse<SmsCodeSending>(request.CodeSending, ignoreCase: true, out var mode);
        var result = await bus.InvokeAsync<Result<SmsProvidersResponse>>(
            new SetSmsCodeSendingCommand(mode, request.Reason, actorUserId, HttpContext.GetPlatformOperatorStamp()),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : StatusCode(StatusOf(result.Error), result.Error);
    }

    private static int StatusOf(Error error) =>
        error.Code switch
        {
            "SmsProvider.NotSupported" => StatusCodes.Status404NotFound,
            "SmsProvider.ActorRequired" => StatusCodes.Status403Forbidden,
            "SmsProvider.CredentialsRejected"
            or "SmsProvider.NotConfigured"
            or "SmsProvider.CodeNumberRequired"
            or "SmsProvider.RoutingMissing" => StatusCodes.Status422UnprocessableEntity,
            "SmsProvider.EncryptionKeyMissing" or "SmsProvider.Unreachable" => StatusCodes.Status503ServiceUnavailable,
            _ => StatusCodes.Status400BadRequest,
        };
}
