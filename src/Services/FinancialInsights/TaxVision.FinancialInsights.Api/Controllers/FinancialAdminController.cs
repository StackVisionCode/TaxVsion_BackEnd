using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Authorization;
using BuildingBlocks.Results;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.Platform;
using BuildingBlocks.Web.RateLimiting;
using BuildingBlocks.Web.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using TaxVision.FinancialInsights.Api.Results;
using TaxVision.FinancialInsights.Application.Imports.Commands;
using TaxVision.FinancialInsights.Application.Platform;
using Wolverine;

namespace TaxVision.FinancialInsights.Api.Controllers;

/// <summary>Operaciones de plataforma (PlatformAdmin). El tenant va por query.</summary>
[ApiController]
[Authorize]
[Route("financial/admin")]
[AllowActorTypes(ActorType.PlatformAdmin)]
public sealed class FinancialAdminController(IMessageBus bus) : ControllerBase
{
    /// <summary>V2-F8-L12: OCR fallidos o en revisión por código, procesos atascados y reservas caducadas.</summary>
    [HttpGet("operations")]
    [HasPermission(PlatformPermissions.SystemHealthRead)]
    [RateLimit("financial.f.import_batch_read")]
    [ProducesResponseType<FinancialOperationsSummaryResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Operations(CancellationToken ct) =>
        Ok(await bus.InvokeAsync<FinancialOperationsSummaryResponse>(new GetFinancialOperationsSummaryQuery(), ct));

    /// <summary>V2-F8-L12: documentos, tokens y coste estimado por modelo en una ventana (por defecto, el mes UTC).</summary>
    [HttpGet("ai-usage")]
    [HasPermission(PlatformPermissions.UsageGlobalRead)]
    [RateLimit("financial.f.import_batch_read")]
    [ProducesResponseType<AiUsageResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> AiUsage([FromQuery] DateTime? from, [FromQuery] DateTime? to, CancellationToken ct)
    {
        var result = await bus.InvokeAsync<Result<AiUsageResponse>>(new GetAiUsageQuery(Utc(from), Utc(to)), ct);
        return result.IsSuccess ? Ok(result.Value) : BadRequest(result.Error);
    }

    /// <summary>Versiones de precio de cada modelo de IA, con la vigente marcada.</summary>
    [HttpGet("ai-model-prices")]
    [HasPermission(PlatformPermissions.ConfigRead)]
    [RateLimit("financial.f.import_batch_read")]
    [ProducesResponseType<AiModelPricesResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> AiModelPrices(CancellationToken ct) =>
        Ok(await bus.InvokeAsync<AiModelPricesResponse>(new ListAiModelPricesQuery(), ct));

    /// <summary>Cuerpo del cambio de precio; el motivo va aquí, nunca en la URL.</summary>
    public sealed record SetAiModelPriceRequest(
        decimal InputPerMillion,
        decimal OutputPerMillion,
        string? Currency,
        DateTime? EffectiveFromUtc,
        string? Reason
    );

    /// <summary>Fija el precio por millón de tokens de un modelo (nueva versión, o corrige la de esa fecha).</summary>
    [HttpPut("ai-model-prices/{model}")]
    [HasPermission(PlatformPermissions.CostRatesManage)]
    [RequireRecentAuthentication(Minutes = 10)]
    [RateLimit("financial.i.import_batch_create")]
    [ProducesResponseType<AiModelPriceItem>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> SetAiModelPrice(string model, SetAiModelPriceRequest request, CancellationToken ct)
    {
        if (!User.TryGetUserId(out var actorUserId))
            return Unauthorized();
        var result = await bus.InvokeAsync<Result<AiModelPriceItem>>(
            new SetAiModelPriceCommand(
                model,
                request.InputPerMillion,
                request.OutputPerMillion,
                request.Currency,
                Utc(request.EffectiveFromUtc),
                request.Reason,
                actorUserId,
                HttpContext.GetPlatformOperatorStamp()
            ),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : BadRequest(result.Error);
    }

    /// <summary>Tope de categorías propias que cada oficina puede tener activas.</summary>
    [HttpGet("office-category-policy")]
    [HasPermission(PlatformPermissions.ConfigRead)]
    [RateLimit("financial.f.import_batch_read")]
    [ProducesResponseType<OfficeCategoryPolicyView>(StatusCodes.Status200OK)]
    public async Task<IActionResult> OfficeCategoryPolicy(CancellationToken ct) =>
        Ok(await bus.InvokeAsync<OfficeCategoryPolicyView>(new GetOfficeCategoryPolicyQuery(), ct));

    public sealed record SetOfficeCategoryLimitRequest(int Limit, string? Reason);

    /// <summary>Cambia el tope para todas las oficinas. Con motivo; queda en la auditoría de operadores.</summary>
    [HttpPut("office-category-policy")]
    [HasPermission(PlatformPermissions.QuotaPolicyManage)]
    [RequireRecentAuthentication(Minutes = 10)]
    [RateLimit("financial.i.import_batch_create")]
    [ProducesResponseType<OfficeCategoryPolicyView>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> SetOfficeCategoryLimit(SetOfficeCategoryLimitRequest request, CancellationToken ct)
    {
        if (!User.TryGetUserId(out var actorUserId))
            return Unauthorized();
        var result = await bus.InvokeAsync<Result<OfficeCategoryPolicyView>>(
            new SetOfficeCategoryLimitCommand(
                request.Limit,
                request.Reason,
                actorUserId,
                HttpContext.GetPlatformOperatorStamp()
            ),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : BadRequest(result.Error);
    }

    private static DateTime? Utc(DateTime? value) =>
        value is { } v
            ? (v.Kind == DateTimeKind.Unspecified ? DateTime.SpecifyKind(v, DateTimeKind.Utc) : v.ToUniversalTime())
            : null;

    /// <summary>Motivo de la reposición: en el cuerpo, nunca en la URL.</summary>
    public sealed record RedeclareFileSourcesRequest(string? Reason);

    /// <summary>
    /// Backfill de la biblioteca de archivos: re-declara en CloudStorage el archivo de cada documento de los lotes
    /// del tenant como estado de cuenta. <c>dryRun=true</c> (default) solo cuenta. Idempotente.
    /// </summary>
    [HttpPost("redeclare-file-sources")]
    [HasPermission(PlatformPermissions.OperationsRepair)]
    [RateLimit("financial.i.import_batch_create")]
    [ProducesResponseType<RedeclaredFileSourcesReport>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> RedeclareFileSources(
        [FromQuery] Guid tenantId,
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] RedeclareFileSourcesRequest? request,
        [FromQuery] bool dryRun = true,
        CancellationToken ct = default
    )
    {
        var result = await bus.InvokeAsync<Result<RedeclaredFileSourcesReport>>(
            new RedeclareFileSourcesCommand(
                tenantId,
                dryRun,
                request?.Reason ?? "",
                HttpContext.GetPlatformOperatorStamp()
            ),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToFinancialHttpStatusCode(), result.Error);
    }
}
