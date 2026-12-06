using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Authorization;
using BuildingBlocks.Results;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.Platform;
using BuildingBlocks.Web.RateLimiting;
using BuildingBlocks.Web.Results;
using BuildingBlocks.Web.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaxVision.Auth.Api.Common;
using TaxVision.Auth.Application.TenantDomains.ReservedSubdomains;
using Wolverine;

namespace TaxVision.Auth.Api.Controllers;

/// <summary>
/// Lista extra de subdominios reservados (la base vive en el código). Leer pide config.read; agregar o quitar pide
/// settings.domain.manage, reautenticación reciente y motivo; todo queda en la auditoría.
/// </summary>
[ApiController]
[Route("auth/platform/reserved-subdomains")]
[Authorize]
[AllowActorTypes(ActorType.PlatformAdmin)]
public sealed class PlatformReservedSubdomainsController(IMessageBus bus) : ControllerBase
{
    public sealed record AddReservedSubdomainRequest(string? Slug, string? Reason);

    public sealed record RemoveReservedSubdomainRequest(string? Reason);

    [HttpGet]
    [HasPermission(PlatformPermissions.ConfigRead)]
    [RateLimit("auth.f.user_read")]
    [ProducesResponseType<ReservedSubdomainsResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> List(CancellationToken ct) =>
        Ok(await bus.InvokeAsync<ReservedSubdomainsResponse>(new ListReservedSubdomainsQuery(), ct));

    // La lista base por categoría y sus reglas; no cambia sin desplegar.
    [HttpGet("built-in")]
    [HasPermission(PlatformPermissions.ConfigRead)]
    [RateLimit("auth.f.user_read")]
    [ProducesResponseType<BuiltInReservedSubdomainsResponse>(StatusCodes.Status200OK)]
    public IActionResult BuiltIn() => Ok(BuiltInReservedSubdomains.Build());

    [HttpGet("check")]
    [HasPermission(PlatformPermissions.ConfigRead)]
    [RateLimit("auth.f.user_read")]
    [ProducesResponseType<ReservedSubdomainCheckResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Check([FromQuery] string? slug, CancellationToken ct) =>
        Ok(await bus.InvokeAsync<ReservedSubdomainCheckResponse>(new CheckReservedSubdomainQuery(slug), ct));

    [HttpPost]
    [HasPermission(PlatformPermissions.SettingsDomainManage)]
    [RequireRecentAuthentication]
    [RateLimit("auth.g.user_manage")]
    [ProducesResponseType<AddedReservedSubdomainResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<Error>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Add(AddReservedSubdomainRequest request, CancellationToken ct)
    {
        if (!User.TryGetUserId(out var userId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result<AddedReservedSubdomainResponse>>(
            new AddReservedSubdomainCommand(
                userId,
                request.Slug,
                request.Reason,
                HttpContext.GetPlatformOperatorStamp()
            ),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : Failure(result.Error);
    }

    [HttpPost("{entryId:guid}/remove")]
    [HasPermission(PlatformPermissions.SettingsDomainManage)]
    [RequireRecentAuthentication]
    [RateLimit("auth.g.user_manage")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<Error>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Remove(Guid entryId, RemoveReservedSubdomainRequest request, CancellationToken ct)
    {
        var result = await bus.InvokeAsync<Result>(
            new RemoveReservedSubdomainCommand(entryId, request.Reason, HttpContext.GetPlatformOperatorStamp()),
            ct
        );
        return result.IsSuccess ? NoContent() : Failure(result.Error);
    }

    private ObjectResult Failure(Error error) =>
        StatusCode(
            error.Code == ReservedSubdomainErrors.NotFound.Code ? StatusCodes.Status404NotFound
                : error.Code == ReservedSubdomainErrors.AlreadyInBase.Code
                || error.Code == ReservedSubdomainErrors.Duplicate.Code
                    ? StatusCodes.Status409Conflict
                : error.ToHttpStatusCode(),
            error
        );
}
