using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Results;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.RateLimiting;
using BuildingBlocks.Web.Results;
using BuildingBlocks.Web.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaxVision.Auth.Application.Users.Privacy;
using Wolverine;

namespace TaxVision.Auth.Api.Controllers;

/// <summary>
/// PB-08 (D-94): derechos del personal sobre sus datos desde el perfil del CRM. Descargar exige reautenticación y deja
/// un enlace de corta vida; pedir el borrado crea la solicitud en la bandeja de privacidad de la oficina.
/// </summary>
[ApiController]
[Route("auth/me")]
[Authorize]
[AllowActorTypes(ActorType.TenantEmployee, ActorType.TenantAdmin)]
public sealed class MeDataRightsController(IMessageBus bus) : ControllerBase
{
    [HttpPost("data-export")]
    [RequireRecentAuthentication]
    [RateLimit("auth.n.credential_admin")]
    [ProducesResponseType<MyDataExportLinkResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Export(CancellationToken ct)
    {
        if (!User.TryGetUserId(out var userId) || !User.TryGetTenantId(out var tenantId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result<MyDataExportResponse>>(new ExportMyDataCommand(tenantId, userId), ct);
        if (result.IsFailure)
            return Failure(result.Error);

        Response.Headers.CacheControl = "no-store";
        return Ok(
            new MyDataExportLinkResponse(
                $"auth/me/data-export/{result.Value.DownloadToken:N}",
                result.Value.ExpiresAtUtc
            )
        );
    }

    [HttpGet("data-export/{token:guid}")]
    [RateLimit("auth.f.user_read")]
    public async Task<IActionResult> Download(Guid token, CancellationToken ct)
    {
        if (!User.TryGetUserId(out var userId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result<MyDataExportFile>>(new DownloadMyDataExportQuery(userId, token), ct);
        if (result.IsFailure)
            return NotFound(result.Error);

        Response.Headers.CacheControl = "no-store";
        return File(result.Value.Content, "application/json", result.Value.FileName);
    }

    [HttpPost("privacy/deletion-request")]
    [RateLimit("auth.n.credential_admin")]
    [ProducesResponseType(StatusCodes.Status202Accepted)]
    public async Task<IActionResult> RequestDeletion([FromBody] MyDeletionRequestBody? body, CancellationToken ct)
    {
        if (!User.TryGetUserId(out var userId) || !User.TryGetTenantId(out var tenantId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result>(
            new RequestMyAccountDeletionCommand(tenantId, userId, body?.Details),
            ct
        );
        return result.IsSuccess ? Accepted() : Failure(result.Error);
    }

    private ObjectResult Failure(Error error) => StatusCode(error.ToHttpStatusCode(), error);
}

public sealed record MyDataExportLinkResponse(string DownloadUrl, DateTime ExpiresAtUtc);

public sealed record MyDeletionRequestBody(string? Details);
