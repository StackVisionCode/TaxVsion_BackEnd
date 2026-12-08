using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Authorization;
using BuildingBlocks.Results;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.Platform;
using BuildingBlocks.Web.RateLimiting;
using BuildingBlocks.Web.Results;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaxVision.Mobile.Api.Requests;
using TaxVision.Mobile.Application.Platform.MileageRates;
using Wolverine;

namespace TaxVision.Mobile.Api.Controllers;

/// <summary>
/// Catálogo de tasas por milla del IRS y plazo mínimo del recorrido GPS. Solo PlatformAdmin; quien cambia sale del JWT.
/// </summary>
[ApiController]
[Authorize]
[Route("mobile/platform/mileage-rates")]
[AllowActorTypes(ActorType.PlatformAdmin)]
public sealed class MileageRatesPlatformController(IMessageBus bus) : ControllerBase
{
    [HttpGet]
    [HasPermission(PlatformPermissions.ConfigRead)]
    [RateLimit("mobile.f.trip_read")]
    [ProducesResponseType<IReadOnlyList<StandardRateItem>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> List(CancellationToken ct) =>
        Ok(await bus.InvokeAsync<IReadOnlyList<StandardRateItem>>(new ListStandardRateVersionsQuery(), ct));

    [HttpPost]
    [HasPermission(PlatformPermissions.MileageRatesManage)]
    [RateLimit("mobile.g.trip_write")]
    [ProducesResponseType<IReadOnlyList<StandardRateItem>>(StatusCodes.Status201Created)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<Error>(StatusCodes.Status409Conflict)]
    public Task<IActionResult> Publish(PublishStandardRatesRequest request, CancellationToken ct) =>
        Change<IReadOnlyList<StandardRateItem>>(
            actor => new PublishStandardRatesCommand(
                request.EffectiveFrom,
                request.Source,
                request.SourceUrl,
                request.Rates,
                actor
            ),
            StatusCodes.Status201Created,
            ct
        );

    [HttpPost("correct")]
    [HasPermission(PlatformPermissions.MileageRatesManage)]
    [RateLimit("mobile.g.trip_write")]
    [ProducesResponseType<IReadOnlyList<StandardRateItem>>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<Error>(StatusCodes.Status409Conflict)]
    public Task<IActionResult> Correct(CorrectStandardRatesRequest request, CancellationToken ct) =>
        Change<IReadOnlyList<StandardRateItem>>(
            actor => new CorrectStandardRatesCommand(
                request.RateIds,
                request.RatePerMile,
                request.Source,
                request.SourceUrl,
                request.Reason,
                actor
            ),
            StatusCodes.Status200OK,
            ct
        );

    [HttpPost("withdraw")]
    [HasPermission(PlatformPermissions.MileageRatesManage)]
    [RateLimit("mobile.g.trip_write")]
    [ProducesResponseType<IReadOnlyList<StandardRateItem>>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<Error>(StatusCodes.Status409Conflict)]
    public Task<IActionResult> Withdraw(WithdrawStandardRatesRequest request, CancellationToken ct) =>
        Change<IReadOnlyList<StandardRateItem>>(
            actor => new WithdrawStandardRatesCommand(request.RateIds, request.Reason, actor),
            StatusCodes.Status200OK,
            ct
        );

    /// <summary>Cuántos viajes cerrados cambiarían; no cambia nada.</summary>
    [HttpGet("recalculation")]
    [HasPermission(PlatformPermissions.ConfigRead)]
    [RateLimit("mobile.f.trip_read")]
    [ProducesResponseType<DeductionRecalculationPreview>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Preview([FromQuery] string? purpose, [FromQuery] int year, CancellationToken ct) =>
        Respond(
            await bus.InvokeAsync<Result<DeductionRecalculationPreview>>(
                new PreviewDeductionRecalculationQuery(purpose, year),
                ct
            ),
            StatusCodes.Status200OK
        );

    /// <summary>Recalcula un lote; se repite mientras <c>hasMore</c> sea verdadero.</summary>
    [HttpPost("recalculation")]
    [HasPermission(PlatformPermissions.MileageRatesManage)]
    [RateLimit("mobile.g.trip_write")]
    [ProducesResponseType<DeductionRecalculationResult>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    public Task<IActionResult> Recalculate(RecalculateDeductionsRequest request, CancellationToken ct) =>
        Change<DeductionRecalculationResult>(
            actor => new RecalculateDeductionsCommand(request.Purpose, request.Year, request.Reason, actor),
            StatusCodes.Status200OK,
            ct
        );

    [HttpGet("policy")]
    [HasPermission(PlatformPermissions.ConfigRead)]
    [RateLimit("mobile.f.trip_read")]
    [ProducesResponseType<MileagePolicyResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetPolicy(CancellationToken ct) =>
        Ok(await bus.InvokeAsync<MileagePolicyResponse>(new GetMileagePolicyQuery(), ct));

    [HttpPut("policy")]
    [HasPermission(PlatformPermissions.MileageRatesManage)]
    [RateLimit("mobile.g.trip_write")]
    [ProducesResponseType<MileagePolicyResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    public Task<IActionResult> ChangePolicy(ChangeMileagePolicyRequest request, CancellationToken ct) =>
        Change<MileagePolicyResponse>(
            actor => new ChangeMileagePolicyCommand(request.MinimumRetentionYears, request.Reason, actor),
            StatusCodes.Status200OK,
            ct
        );

    private async Task<IActionResult> Change<T>(
        Func<MileageOperator, object> command,
        int successStatus,
        CancellationToken ct
    )
    {
        if (!User.TryGetUserId(out var userId))
            return Unauthorized();
        var actor = new MileageOperator(userId, HttpContext.GetPlatformOperatorStamp());
        return Respond(await bus.InvokeAsync<Result<T>>(command(actor), ct), successStatus);
    }

    private ObjectResult Respond<T>(Result<T> result, int successStatus) =>
        result.IsSuccess
            ? StatusCode(successStatus, result.Value)
            : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
}
