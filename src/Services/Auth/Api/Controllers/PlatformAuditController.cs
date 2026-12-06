using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Authorization;
using BuildingBlocks.Common;
using BuildingBlocks.Results;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.Csv;
using BuildingBlocks.Web.RateLimiting;
using BuildingBlocks.Web.Results;
using BuildingBlocks.Web.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaxVision.Auth.Application.Platform.Queries;
using Wolverine;

namespace TaxVision.Auth.Api.Controllers;

/// <summary>
/// Auditoría de operadores para el Auditor (V2-F2-L03): consulta paginada y exportación CSV acotada.
/// Las dos se registran como lectura sensible.
/// </summary>
[ApiController]
[Route("auth/platform/audit")]
[Authorize]
[AllowActorTypes(ActorType.PlatformAdmin)]
public sealed class PlatformAuditController(IMessageBus bus) : ControllerBase
{
    public sealed record ExportPlatformAuditRequest(
        DateTime FromUtc,
        DateTime ToUtc,
        Guid? OperatorUserId,
        Guid? TargetTenantId,
        string? Action
    );

    [HttpGet]
    [HasPermission(PlatformPermissions.AuditRead)]
    [RateLimit("auth.f.user_read")]
    [ProducesResponseType<PagedResult<PlatformAuditEntryResponse>>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> List(
        [FromQuery] Guid? operatorUserId,
        [FromQuery] Guid? targetTenantId,
        [FromQuery] string? action,
        [FromQuery] DateTime? fromUtc,
        [FromQuery] DateTime? toUtc,
        [FromQuery] int page = 1,
        [FromQuery] int size = 50,
        CancellationToken ct = default
    )
    {
        if (!User.TryGetUserId(out var requestedBy))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result<PagedResult<PlatformAuditEntryResponse>>>(
            new ListPlatformAuditQuery(
                requestedBy,
                operatorUserId,
                targetTenantId,
                action,
                ToUtc(fromUtc),
                ToUtc(toUtc),
                page,
                size
            ),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    [HttpPost("export")]
    [HasPermission(PlatformPermissions.AuditExport)]
    [RequireRecentAuthentication]
    [RateLimit("auth.g.onboarding_admin_manage")]
    [Produces("text/csv")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Export(ExportPlatformAuditRequest request, CancellationToken ct)
    {
        if (!User.TryGetUserId(out var requestedBy))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result<PlatformAuditExport>>(
            new ExportPlatformAuditCommand(
                requestedBy,
                ToUtc(request.FromUtc)!.Value,
                ToUtc(request.ToUtc)!.Value,
                request.OperatorUserId,
                request.TargetTenantId,
                request.Action
            ),
            ct
        );
        if (result.IsFailure)
            return StatusCode(result.Error.ToHttpStatusCode(), result.Error);

        var export = result.Value;
        return File(CsvWriter.WriteWithBom(export.Headers, export.Rows), "text/csv", export.FileName);
    }

    // Una fecha sin zona se toma como UTC.
    private static DateTime? ToUtc(DateTime? value) =>
        value switch
        {
            null => null,
            { Kind: DateTimeKind.Utc } utc => utc,
            { Kind: DateTimeKind.Local } local => local.ToUniversalTime(),
            { } unspecified => DateTime.SpecifyKind(unspecified, DateTimeKind.Utc),
        };
}
