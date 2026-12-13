using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Authorization;
using BuildingBlocks.Common;
using BuildingBlocks.Results;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.Platform;
using BuildingBlocks.Web.RateLimiting;
using BuildingBlocks.Web.Results;
using BuildingBlocks.Web.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaxVision.Wallet.Api.Idempotency;
using TaxVision.Wallet.Application.Activity;
using TaxVision.Wallet.Application.Activity.Abstractions;
using TaxVision.Wallet.Application.Activity.Queries;
using TaxVision.Wallet.Application.Platform;
using TaxVision.Wallet.Application.Pricing;
using Wolverine;

namespace TaxVision.Wallet.Api.Controllers;

/// <summary>
/// Wallet de una oficina desde la consola de plataforma (V2-F6-L16): saldo, ledger, gasto, ajuste manual, congelar y
/// gasto global. Solo PlatformAdmin; cada acción con su permiso <c>platform.wallet.*</c>. Las escrituras piden
/// motivo, reautenticación reciente e <c>Idempotency-Key</c>, y quedan en la auditoría del operador.
/// </summary>
[ApiController]
[Route("wallet/platform")]
[Authorize]
[AllowActorTypes(ActorType.PlatformAdmin)]
public sealed class PlatformWalletController(IMessageBus bus) : ControllerBase
{
    private const int DefaultSize = 20;

    /// <param name="AmountMicros">Con signo: positivo abona, negativo debita.</param>
    public sealed record AdjustRequest(long AmountMicros, string? Reason);

    public sealed record ReasonRequest(string? Reason);

    public sealed record UpdateSettingsRequest(long MaxAdjustmentMicros, string? Reason);

    /// <summary>Saldo de la oficina (micros). Leer no crea el monedero.</summary>
    [HttpGet("tenants/{tenantId:guid}")]
    [HasPermission(PlatformPermissions.WalletRead)]
    [RateLimit("wallet.f.get")]
    [ProducesResponseType<PlatformWalletView>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Get(Guid tenantId, CancellationToken ct)
    {
        var result = await bus.InvokeAsync<Result<PlatformWalletView>>(
            new GetPlatformWalletQuery(tenantId, HttpContext.GetPlatformOperatorStamp()),
            ct
        );
        return ToResponse(result);
    }

    /// <summary>Ledger de la oficina, más recientes primero; mismos filtros que el de la oficina.</summary>
    [HttpGet("tenants/{tenantId:guid}/transactions")]
    [HasPermission(PlatformPermissions.WalletRead)]
    [RateLimit("wallet.f.list")]
    [ProducesResponseType<PagedResult<PlatformLedgerEntryView>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Transactions(
        Guid tenantId,
        [FromQuery] int page,
        [FromQuery] int size,
        [FromQuery] TransactionKind? kind,
        [FromQuery] string? from,
        [FromQuery] string? to,
        CancellationToken ct
    )
    {
        var query = new ListPlatformLedgerQuery(
            tenantId,
            page < 1 ? 1 : page,
            size is < 1 or > 100 ? DefaultSize : size,
            kind ?? TransactionKind.All,
            from,
            to,
            HttpContext.GetPlatformOperatorStamp()
        );
        var result = await bus.InvokeAsync<Result<PagedResult<PlatformLedgerEntryView>>>(query, ct);
        return ToResponse(result);
    }

    /// <summary>Gasto de la oficina en el rango (por defecto, su mes), por día y por canal.</summary>
    [HttpGet("tenants/{tenantId:guid}/summary")]
    [HasPermission(PlatformPermissions.WalletRead)]
    [RateLimit("wallet.f.get")]
    [ProducesResponseType<WalletSummaryView>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Summary(
        Guid tenantId,
        [FromQuery] string? from,
        [FromQuery] string? to,
        CancellationToken ct
    )
    {
        var result = await bus.InvokeAsync<Result<WalletSummaryView>>(
            new GetPlatformWalletSummaryQuery(tenantId, from, to, HttpContext.GetPlatformOperatorStamp()),
            ct
        );
        return ToResponse(result);
    }

    /// <summary>Abono o débito manual. Exige <c>Idempotency-Key</c>; el débito nunca deja saldo negativo.</summary>
    [HttpPost("tenants/{tenantId:guid}/adjustments")]
    [HasPermission(PlatformPermissions.WalletAdjust)]
    [RequireRecentAuthentication(Minutes = 10)]
    [AdminIdempotent]
    [RateLimit("wallet.g.topup")]
    [ProducesResponseType<PlatformWalletAdjustmentView>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<Error>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<Error>(StatusCodes.Status422UnprocessableEntity)]
    public async Task<IActionResult> Adjust(Guid tenantId, AdjustRequest request, CancellationToken ct)
    {
        if (!User.TryGetUserId(out var operatorUserId))
            return Unauthorized();

        var key = Request.Headers[AdminIdempotencyFilter.HeaderName].ToString();
        var result = await bus.InvokeAsync<Result<PlatformWalletAdjustmentView>>(
            new AdjustWalletByOperatorCommand(
                tenantId,
                operatorUserId,
                request.AmountMicros,
                request.Reason,
                key,
                HttpContext.GetPlatformOperatorStamp()
            ),
            ct
        );
        return ToResponse(result);
    }

    /// <summary>Congela el monedero: bloquea gastos nuevos; las recargas confirmadas se siguen acreditando.</summary>
    [HttpPost("tenants/{tenantId:guid}/freeze")]
    [HasPermission(PlatformPermissions.WalletFreeze)]
    [RequireRecentAuthentication(Minutes = 10)]
    [AdminIdempotent]
    [RateLimit("wallet.g.topup")]
    [ProducesResponseType<PlatformWalletView>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Freeze(Guid tenantId, ReasonRequest request, CancellationToken ct)
    {
        var result = await bus.InvokeAsync<Result<PlatformWalletView>>(
            new SetWalletFrozenByOperatorCommand(
                tenantId,
                Frozen: true,
                request.Reason,
                HttpContext.GetPlatformOperatorStamp()
            ),
            ct
        );
        return ToResponse(result);
    }

    [HttpPost("tenants/{tenantId:guid}/unfreeze")]
    [HasPermission(PlatformPermissions.WalletFreeze)]
    [RequireRecentAuthentication(Minutes = 10)]
    [AdminIdempotent]
    [RateLimit("wallet.g.topup")]
    [ProducesResponseType<PlatformWalletView>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<Error>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Unfreeze(Guid tenantId, ReasonRequest request, CancellationToken ct)
    {
        var result = await bus.InvokeAsync<Result<PlatformWalletView>>(
            new SetWalletFrozenByOperatorCommand(
                tenantId,
                Frozen: false,
                request.Reason,
                HttpContext.GetPlatformOperatorStamp()
            ),
            ct
        );
        return ToResponse(result);
    }

    /// <summary>Gasto global (UTC). Sin rango: los últimos 30 días; <c>top</c> oficinas que más gastaron (1–50).</summary>
    [HttpGet("spend")]
    [HasPermission(PlatformPermissions.WalletRead)]
    [RateLimit("wallet.f.list")]
    [ProducesResponseType<PlatformWalletSpendView>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Spend(
        [FromQuery] string? from,
        [FromQuery] string? to,
        [FromQuery] int top = 10,
        CancellationToken ct = default
    )
    {
        var result = await bus.InvokeAsync<Result<PlatformWalletSpendView>>(
            new GetPlatformWalletSpendQuery(from, to, top),
            ct
        );
        return ToResponse(result);
    }

    /// <summary>Precios de campaña: versión vigente e historial (publicar sigue en <c>wallet/pricing/publish</c>).</summary>
    [HttpGet("pricing")]
    [HasPermission(PlatformPermissions.WalletRead)]
    [RateLimit("wallet.f.get")]
    [ProducesResponseType<PlatformPricingView>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Pricing(CancellationToken ct)
    {
        var result = await bus.InvokeAsync<Result<PlatformPricingView>>(new GetPlatformPricingQuery(), ct);
        return ToResponse(result);
    }

    /// <summary>Ajustes de plataforma de Wallet: tope por ajuste manual.</summary>
    [HttpGet("settings")]
    [HasPermission(PlatformPermissions.WalletRead)]
    [RateLimit("wallet.f.get")]
    [ProducesResponseType<WalletPlatformSettingsView>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetSettings(CancellationToken ct)
    {
        var result = await bus.InvokeAsync<Result<WalletPlatformSettingsView>>(
            new GetWalletPlatformSettingsQuery(),
            ct
        );
        return ToResponse(result);
    }

    [HttpPut("settings")]
    [HasPermission(PlatformPermissions.WalletFreeze)]
    [RequireRecentAuthentication(Minutes = 10)]
    [AdminIdempotent]
    [RateLimit("wallet.g.topup")]
    [ProducesResponseType<WalletPlatformSettingsView>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> UpdateSettings(UpdateSettingsRequest request, CancellationToken ct)
    {
        if (!User.TryGetUserId(out var operatorUserId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result<WalletPlatformSettingsView>>(
            new UpdateWalletPlatformSettingsCommand(
                operatorUserId,
                request.MaxAdjustmentMicros,
                request.Reason,
                HttpContext.GetPlatformOperatorStamp()
            ),
            ct
        );
        return ToResponse(result);
    }

    private IActionResult ToResponse<T>(Result<T> result) =>
        result.IsSuccess ? Ok(result.Value) : StatusCode(StatusOf(result.Error), result.Error);

    private static int StatusOf(Error error) =>
        error.Code switch
        {
            "Wallet.NotFound" => StatusCodes.Status404NotFound,
            "Wallet.AdjustmentConflict" or "Wallet.AlreadyFrozen" or "Wallet.NotFrozen" or "Wallet.NegativeBalance" =>
                StatusCodes.Status409Conflict,
            "Wallet.InsufficientFunds" or "Wallet.AdjustmentAboveLimit" => StatusCodes.Status422UnprocessableEntity,
            _ => error.ToHttpStatusCode(),
        };
}
