using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Authorization;
using BuildingBlocks.Common;
using BuildingBlocks.Results;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.Csv;
using BuildingBlocks.Web.Platform;
using BuildingBlocks.Web.RateLimiting;
using BuildingBlocks.Web.Results;
using BuildingBlocks.Web.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaxVision.Auth.Application.Platform.Incidents;
using TaxVision.Auth.Domain.Platform;
using Wolverine;

namespace TaxVision.Auth.Api.Controllers;

/// <summary>
/// Registro de incidentes de seguridad (DV2-22). Lista, detalle y exportación piden incidents.read (la exportación,
/// reautenticación); las escrituras piden incidents.manage, con reautenticación en alcance, avisos y cierre. Toda
/// escritura y la exportación quedan en la auditoría con el sello del operador.
/// </summary>
[ApiController]
[Route("auth/platform/security-incidents")]
[Authorize]
[AllowActorTypes(ActorType.PlatformAdmin)]
public sealed class PlatformSecurityIncidentsController(IMessageBus bus) : ControllerBase
{
    public sealed record RecordIncidentRequest(
        string? Title,
        DateTime DiscoveredAtUtc,
        SecurityIncidentSeverity Severity,
        SecurityIncidentDataEncryption DataEncryption,
        string? Reason
    );

    public sealed record AffectedOfficeBody(
        Guid TenantId,
        Dictionary<string, int>? AffectedByState,
        string? NoNoticeReason
    );

    public sealed record UpdateScopeRequest(IReadOnlyList<AffectedOfficeBody>? Offices, string? Reason);

    public sealed record ChangeStatusRequest(SecurityIncidentStatus Status, string? Reason);

    public sealed record IncidentReasonRequest(string? Reason);

    public sealed record RecordNoticeRequest(
        SecurityIncidentNoticeKind Kind,
        DateTime SentAtUtc,
        string? Reference,
        Guid? OfficeTenantId
    );

    public sealed record CloseIncidentRequest(string? Summary);

    [HttpGet]
    [HasPermission(PlatformPermissions.SecurityIncidentsRead)]
    [RateLimit("auth.f.user_read")]
    [ProducesResponseType<IReadOnlyList<SecurityIncidentSummary>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> List([FromQuery] SecurityIncidentStatus? status, CancellationToken ct) =>
        Ok(await bus.InvokeAsync<IReadOnlyList<SecurityIncidentSummary>>(new ListSecurityIncidentsQuery(status), ct));

    [HttpGet("{incidentId:guid}")]
    [HasPermission(PlatformPermissions.SecurityIncidentsRead)]
    [RateLimit("auth.f.user_read")]
    [ProducesResponseType<SecurityIncidentDetail>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Get(Guid incidentId, CancellationToken ct) =>
        Reply(await bus.InvokeAsync<Result<SecurityIncidentDetail>>(new GetSecurityIncidentQuery(incidentId), ct));

    [HttpPost]
    [HasPermission(PlatformPermissions.SecurityIncidentsManage)]
    [RateLimit("auth.g.user_manage")]
    [ProducesResponseType<SecurityIncidentDetail>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Record(RecordIncidentRequest request, CancellationToken ct)
    {
        if (!User.TryGetUserId(out var userId))
            return Unauthorized();

        return Reply(
            await bus.InvokeAsync<Result<SecurityIncidentDetail>>(
                new RecordSecurityIncidentCommand(
                    userId,
                    request.Title,
                    request.DiscoveredAtUtc,
                    request.Severity,
                    request.DataEncryption,
                    request.Reason,
                    HttpContext.GetPlatformOperatorStamp()
                ),
                ct
            )
        );
    }

    /// <summary>Reemplaza las oficinas afectadas y sus conteos por estado (solo conteos, nunca nombres).</summary>
    [HttpPut("{incidentId:guid}/scope")]
    [HasPermission(PlatformPermissions.SecurityIncidentsManage)]
    [RequireRecentAuthentication]
    [RateLimit("auth.g.user_manage")]
    [ProducesResponseType<SecurityIncidentDetail>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<Error>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<Error>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> UpdateScope(Guid incidentId, UpdateScopeRequest request, CancellationToken ct)
    {
        if (!User.TryGetUserId(out var userId))
            return Unauthorized();

        var offices = (request.Offices ?? [])
            .Select(office => new AffectedOfficeRequest(office.TenantId, office.AffectedByState, office.NoNoticeReason))
            .ToList();
        return Reply(
            await bus.InvokeAsync<Result<SecurityIncidentDetail>>(
                new UpdateSecurityIncidentScopeCommand(
                    incidentId,
                    userId,
                    offices,
                    request.Reason,
                    HttpContext.GetPlatformOperatorStamp()
                ),
                ct
            )
        );
    }

    [HttpPost("{incidentId:guid}/status")]
    [HasPermission(PlatformPermissions.SecurityIncidentsManage)]
    [RateLimit("auth.g.user_manage")]
    [ProducesResponseType<SecurityIncidentDetail>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<Error>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<Error>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> ChangeStatus(Guid incidentId, ChangeStatusRequest request, CancellationToken ct)
    {
        if (!User.TryGetUserId(out var userId))
            return Unauthorized();

        return Reply(
            await bus.InvokeAsync<Result<SecurityIncidentDetail>>(
                new ChangeSecurityIncidentStatusCommand(
                    incidentId,
                    userId,
                    request.Status,
                    request.Reason,
                    HttpContext.GetPlatformOperatorStamp()
                ),
                ct
            )
        );
    }

    /// <summary>Pide el aviso a cada oficina pendiente: un correo a los administradores de cada una.</summary>
    [HttpPost("{incidentId:guid}/office-notices")]
    [HasPermission(PlatformPermissions.SecurityIncidentsManage)]
    [RequireRecentAuthentication]
    [RateLimit("auth.g.user_manage")]
    [ProducesResponseType<SecurityIncidentDetail>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<Error>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<Error>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> RequestOfficeNotices(
        Guid incidentId,
        IncidentReasonRequest request,
        CancellationToken ct
    )
    {
        if (!User.TryGetUserId(out var userId))
            return Unauthorized();

        return Reply(
            await bus.InvokeAsync<Result<SecurityIncidentDetail>>(
                new RequestIncidentOfficeNoticesCommand(
                    incidentId,
                    userId,
                    request.Reason,
                    HttpContext.GetPlatformOperatorStamp()
                ),
                ct
            )
        );
    }

    /// <summary>Registra un aviso hecho fuera del sistema (a una oficina, a la FTC u otro).</summary>
    [HttpPost("{incidentId:guid}/notices")]
    [HasPermission(PlatformPermissions.SecurityIncidentsManage)]
    [RequireRecentAuthentication]
    [RateLimit("auth.g.user_manage")]
    [ProducesResponseType<SecurityIncidentDetail>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<Error>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<Error>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> RecordNotice(Guid incidentId, RecordNoticeRequest request, CancellationToken ct)
    {
        if (!User.TryGetUserId(out var userId))
            return Unauthorized();

        return Reply(
            await bus.InvokeAsync<Result<SecurityIncidentDetail>>(
                new RecordIncidentNoticeCommand(
                    incidentId,
                    userId,
                    request.Kind,
                    request.SentAtUtc,
                    request.Reference,
                    request.OfficeTenantId,
                    HttpContext.GetPlatformOperatorStamp()
                ),
                ct
            )
        );
    }

    [HttpPost("{incidentId:guid}/close")]
    [HasPermission(PlatformPermissions.SecurityIncidentsManage)]
    [RequireRecentAuthentication]
    [RateLimit("auth.g.user_manage")]
    [ProducesResponseType<SecurityIncidentDetail>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<Error>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<Error>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Close(Guid incidentId, CloseIncidentRequest request, CancellationToken ct)
    {
        if (!User.TryGetUserId(out var userId))
            return Unauthorized();

        return Reply(
            await bus.InvokeAsync<Result<SecurityIncidentDetail>>(
                new CloseSecurityIncidentCommand(
                    incidentId,
                    userId,
                    request.Summary,
                    HttpContext.GetPlatformOperatorStamp()
                ),
                ct
            )
        );
    }

    /// <summary>CSV de conteos por oficina y estado, sin nombres. Lectura sensible auditada.</summary>
    [HttpPost("{incidentId:guid}/export")]
    [HasPermission(PlatformPermissions.SecurityIncidentsRead)]
    [RequireRecentAuthentication]
    [RateLimit("auth.g.onboarding_admin_manage")]
    [Produces("text/csv")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Export(Guid incidentId, CancellationToken ct)
    {
        if (!User.TryGetUserId(out var userId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result<SecurityIncidentScopeExport>>(
            new ExportSecurityIncidentScopeCommand(incidentId, userId, HttpContext.GetPlatformOperatorStamp()),
            ct
        );
        if (result.IsFailure)
            return Failure(result.Error);

        var export = result.Value;
        return File(CsvWriter.WriteWithBom(export.Headers, export.Rows), "text/csv", export.FileName);
    }

    private static readonly HashSet<string> ConflictCodes =
    [
        SecurityIncidentErrors.Closed.Code,
        SecurityIncidentErrors.InvalidTransition.Code,
        SecurityIncidentErrors.OfficesRequired.Code,
        SecurityIncidentErrors.NotNotifying.Code,
        SecurityIncidentErrors.NoOfficesPending.Code,
        SecurityIncidentErrors.OfficesPending.Code,
        SecurityIncidentErrors.NotifiedOfficeCannotBeRemoved.Code,
    ];

    private IActionResult Reply(Result<SecurityIncidentDetail> result) =>
        result.IsSuccess ? Ok(result.Value) : Failure(result.Error);

    // Códigos propios del registro; el resto, por la regla común.
    private ObjectResult Failure(Error error) =>
        StatusCode(
            error.Code == SecurityIncidentErrors.NotFound.Code ? StatusCodes.Status404NotFound
                : ConflictCodes.Contains(error.Code) ? StatusCodes.Status409Conflict
                : error.ToHttpStatusCode(),
            error
        );
}
