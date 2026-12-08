using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Authorization;
using BuildingBlocks.Common;
using BuildingBlocks.Results;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.Identity;
using BuildingBlocks.Web.RateLimiting;
using BuildingBlocks.Web.Results;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaxVision.Mobile.Application.Trips;
using TaxVision.Mobile.Application.Trips.Commands;
using TaxVision.Mobile.Application.Trips.Queries;
using Wolverine;

namespace TaxVision.Mobile.Api.Controllers;

[ApiController]
[Authorize]
[Route("mobile/mileage-configuration")]
public sealed class MileageConfigurationController(IMessageBus bus) : ControllerBase
{
    public sealed record RetentionPolicyRequest(int? RetentionDays);

    [HttpGet("retention")]
    [AllowActorTypes(ActorType.TenantAdmin, ActorType.PlatformAdmin)]
    [HasPermission(MobilePermissions.RatesManage)]
    [RateLimit("mobile.f.trip_read")]
    [ProducesResponseType<MileageRetentionResponse>(200)]
    public async Task<IActionResult> GetRetention(CancellationToken ct)
    {
        if (!Identity(out var t))
            return Unauthorized();
        return Respond(await bus.InvokeAsync<Result<MileageRetentionResponse>>(new MileageRetentionQuery(t), ct), Ok);
    }

    [HttpPut("retention")]
    [AllowActorTypes(ActorType.TenantAdmin, ActorType.PlatformAdmin)]
    [HasPermission(MobilePermissions.RatesManage)]
    [RateLimit("mobile.g.trip_write")]
    [ProducesResponseType<MileageRetentionResponse>(200)]
    public async Task<IActionResult> SetRetention(RetentionPolicyRequest request, CancellationToken ct)
    {
        if (!Identity(out var t))
            return Unauthorized();
        return Respond(
            await bus.InvokeAsync<Result<MileageRetentionResponse>>(
                new SetMileageRetentionCommand(t, request.RetentionDays),
                ct
            ),
            Ok
        );
    }

    [HttpGet]
    [AllowActorTypes(ActorType.CustomerPortal, ActorType.TenantAdmin, ActorType.PlatformAdmin)]
    [HasPermission(MobilePermissions.ConfigurationRead)]
    [RateLimit("mobile.f.trip_read")]
    [ProducesResponseType<MileageConfigurationResponse>(200)]
    public async Task<IActionResult> Get(
        CancellationToken ct,
        [FromQuery] string purpose = "business",
        [FromQuery] DateOnly? date = null
    )
    {
        if (!Identity(out var t))
            return Unauthorized();
        return Respond(
            await bus.InvokeAsync<Result<MileageConfigurationResponse>>(
                new MileageConfigurationQuery(t, purpose, date),
                ct
            ),
            Ok
        );
    }

    /// <summary>Tasas del IRS de un año, solo lectura: ninguna oficina las cambia.</summary>
    [HttpGet("standard-rates")]
    [AllowActorTypes(ActorType.TenantAdmin, ActorType.PlatformAdmin)]
    [HasPermission(MobilePermissions.ConfigurationRead)]
    [RateLimit("mobile.f.trip_read")]
    [ProducesResponseType<OfficialRatesResponse>(200)]
    public async Task<IActionResult> StandardRates(CancellationToken ct, [FromQuery] int? year = null)
    {
        if (!Identity(out var t))
            return Unauthorized();
        return Respond(
            await bus.InvokeAsync<Result<OfficialRatesResponse>>(new ListStandardRatesQuery(t, year), ct),
            Ok
        );
    }

    [HttpGet("rates")]
    [AllowActorTypes(ActorType.TenantAdmin, ActorType.PlatformAdmin)]
    [HasPermission(MobilePermissions.RatesManage)]
    [RateLimit("mobile.f.trip_read")]
    [ProducesResponseType<PagedResult<MileageRateResponse>>(200)]
    public async Task<IActionResult> Rates(CancellationToken ct, [FromQuery] int page = 1, [FromQuery] int size = 50)
    {
        if (!Identity(out var t))
            return Unauthorized();
        return Respond(
            await bus.InvokeAsync<Result<PagedResult<MileageRateResponse>>>(
                new ListMileageRatesQuery(t, page, size),
                ct
            ),
            Ok
        );
    }

    [HttpPost("rates")]
    [AllowActorTypes(ActorType.TenantAdmin, ActorType.PlatformAdmin)]
    [HasPermission(MobilePermissions.RatesManage)]
    [RateLimit("mobile.g.trip_write")]
    [ProducesResponseType<MileageRateResponse>(201)]
    public async Task<IActionResult> Create(CreateRateInput request, CancellationToken ct)
    {
        if (!Identity(out var t, out var user))
            return Unauthorized();
        return Respond(
            await bus.InvokeAsync<Result<MileageRateResponse>>(new CreateMileageRateCommand(t, user, request), ct),
            v => StatusCode(201, v)
        );
    }

    [HttpDelete("rates/{id:guid}")]
    [AllowActorTypes(ActorType.TenantAdmin, ActorType.PlatformAdmin)]
    [HasPermission(MobilePermissions.RatesManage)]
    [RateLimit("mobile.g.trip_write")]
    [ProducesResponseType(204)]
    public async Task<IActionResult> Remove(Guid id, CancellationToken ct)
    {
        if (!Identity(out var t, out var user))
            return Unauthorized();
        var result = await bus.InvokeAsync<Result>(new RemoveMileageRateCommand(t, user, id), ct);
        return result.IsSuccess ? NoContent() : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    private bool Identity(out Guid tenant) => Identity(out tenant, out _);

    private bool Identity(out Guid tenant, out Guid user)
    {
        Response.Headers.CacheControl = "no-store";
        return this.TryGetTenantAndUser(out tenant, out user);
    }

    private IActionResult Respond<T>(Result<T> result, Func<T, IActionResult> success) =>
        result.IsSuccess ? success(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
}
