using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Authorization;
using BuildingBlocks.Results;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.Csv;
using BuildingBlocks.Web.Platform;
using BuildingBlocks.Web.RateLimiting;
using BuildingBlocks.Web.Results;
using BuildingBlocks.Web.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaxVision.Tenant.Application.Profiles;
using TaxVision.Tenant.Application.Purge;
using TaxVision.Tenant.Application.Tenants.Commands;
using TaxVision.Tenant.Application.Tenants.Platform;
using TaxVision.Tenant.Domain.Enums;
using Wolverine;

namespace TaxVision.Tenant.Api.Controllers;

/// <summary>
/// Oficinas desde la consola de plataforma (V2-F5). Solo PlatformAdmin y cada acción con su permiso
/// <c>platform.tenants.*</c>. La oficina de plataforma responde como inexistente.
/// </summary>
[ApiController]
[Route("platform/tenants")]
[Authorize]
[AllowActorTypes(ActorType.PlatformAdmin)]
public sealed class PlatformTenantsController(IMessageBus bus) : ControllerBase
{
    /// <param name="ExpectedVersion">La versión que leyó el operador; otra = 409.</param>
    public sealed record ChangeStatusRequest(
        EnumTenantStatus.TenantStatus Status,
        string? Reason,
        string? ReasonCode,
        string? TicketId,
        long ExpectedVersion
    );

    /// <param name="ExpectedVersion">La versión que leyó el operador; otra = 409.</param>
    public sealed record CloseRequest(string? Reason, string? ReasonCode, string? TicketId, long ExpectedVersion);

    /// <param name="PurgeScheduledAtUtc">Nueva fecha de purga; más tarde que la actual.</param>
    public sealed record PostponePurgeRequest(DateTime PurgeScheduledAtUtc, string? Reason, long ExpectedVersion);

    /// <summary>Filtros de la exportación: los mismos del directorio, sin página.</summary>
    public sealed record ExportRequest(
        string? Search,
        EnumTenantStatus.TenantStatus? Status,
        string? CommercialStatus,
        string? PlanCode,
        bool? BillingHeld,
        DateTime? CreatedFromUtc,
        DateTime? CreatedToUtc,
        string? Sort
    );

    /// <summary>Directorio de oficinas (V2-F5-L03): búsqueda por nombre o subdominio, filtros, orden y total. `ids` nombra las oficinas de una página (máx. 100).</summary>
    [HttpGet]
    [HasPermission(PlatformPermissions.TenantsRead)]
    [RateLimit("tenant.f.list")]
    [ProducesResponseType<PlatformTenantPage>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> List(
        [FromQuery] string? search,
        [FromQuery] EnumTenantStatus.TenantStatus? status,
        [FromQuery] string? commercialStatus,
        [FromQuery] string? planCode,
        [FromQuery] bool? billingHeld,
        [FromQuery] DateTime? createdFromUtc,
        [FromQuery] DateTime? createdToUtc,
        [FromQuery] string? sort,
        [FromQuery] Guid[]? ids,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 25,
        CancellationToken ct = default
    )
    {
        var filter = new PlatformTenantFilter(
            search,
            status,
            commercialStatus,
            planCode,
            billingHeld,
            AsUtc(createdFromUtc),
            AsUtc(createdToUtc),
            sort,
            ids
        );
        var result = await bus.InvokeAsync<Result<PlatformTenantPage>>(
            new ListPlatformTenantsQuery(filter, page, pageSize),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : StatusCode(StatusOf(result.Error), result.Error);
    }

    /// <summary>CSV del directorio con los mismos filtros, sin datos de clientes. Queda en la auditoría.</summary>
    [HttpPost("export")]
    [HasPermission(PlatformPermissions.TenantsExport)]
    [RateLimit("tenant.f.list")]
    [Produces("text/csv")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Export([FromBody] ExportRequest request, CancellationToken ct)
    {
        var filter = new PlatformTenantFilter(
            request.Search,
            request.Status,
            request.CommercialStatus,
            request.PlanCode,
            request.BillingHeld,
            AsUtc(request.CreatedFromUtc),
            AsUtc(request.CreatedToUtc),
            request.Sort
        );
        var result = await bus.InvokeAsync<Result<PlatformTenantExport>>(
            new ExportPlatformTenantsCommand(filter, HttpContext.GetPlatformOperatorStamp()),
            ct
        );
        if (result.IsFailure)
            return StatusCode(StatusOf(result.Error), result.Error);

        var export = result.Value;
        return File(CsvWriter.WriteWithBom(export.Headers, export.Rows), "text/csv", export.FileName);
    }

    /// <summary>Ficha de la oficina (V2-F5-L04): solo metadatos de la oficina, nunca datos de sus clientes.</summary>
    /// <summary>V2-F6-L08: oficinas de clientes por estado y altas por mes (UTC). Solo conteos.</summary>
    [HttpGet("metrics")]
    [RateLimit("tenant.f.list")]
    [HasPermission(PlatformPermissions.MetricsCommercialRead)]
    [ProducesResponseType<PlatformTenantMetricsResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Metrics([FromQuery] int months = 12, CancellationToken ct = default)
    {
        var result = await bus.InvokeAsync<Result<PlatformTenantMetricsResponse>>(
            new GetPlatformTenantMetricsQuery(months),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : BadRequest(result.Error);
    }

    [HttpGet("{tenantId:guid}")]
    [HasPermission(PlatformPermissions.TenantsRead)]
    [RateLimit("tenant.f.list")]
    [ProducesResponseType<PlatformTenantDetail>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Get(Guid tenantId, CancellationToken ct)
    {
        var result = await bus.InvokeAsync<Result<PlatformTenantDetail>>(new GetPlatformTenantQuery(tenantId), ct);
        return result.IsSuccess ? Ok(result.Value) : StatusCode(StatusOf(result.Error), result.Error);
    }

    /// <summary>Perfil público de la oficina con su EIN enmascarado.</summary>
    [HttpGet("{tenantId:guid}/profile")]
    [HasPermission(PlatformPermissions.TenantsProfileRead)]
    [RateLimit("tenant.f.list")]
    [ProducesResponseType<OfficeProfileResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Profile(Guid tenantId, CancellationToken ct)
    {
        var result = await bus.InvokeAsync<Result<OfficeProfileResponse>>(
            new GetPlatformTenantProfileQuery(tenantId, HttpContext.GetPlatformOperatorStamp()),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : StatusCode(StatusOf(result.Error), result.Error);
    }

    /// <summary>Suspende o reactiva una oficina con motivo. Cerrar tiene su propio flujo (V2-F5-L09).</summary>
    [HttpPost("{tenantId:guid}/status")]
    [HasPermission(PlatformPermissions.TenantsStatusManage)]
    [RequireRecentAuthentication(Minutes = 10)]
    [RateLimit("tenant.g.status_change")]
    [ProducesResponseType<PlatformTenantStatusResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<Error>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<Error>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> ChangeStatus(
        Guid tenantId,
        [FromBody] ChangeStatusRequest request,
        CancellationToken ct
    )
    {
        if (request.Status is not (EnumTenantStatus.TenantStatus.Active or EnumTenantStatus.TenantStatus.Suspended))
            return BadRequest(
                new Error("Tenant.StatusNotAllowed", "Only Active or Suspended can be set here. Use close instead.")
            );
        if (!User.TryGetUserId(out var actorUserId))
            return Forbid();

        var result = await bus.InvokeAsync<Result<PlatformTenantStatusResponse>>(
            new ChangePlatformTenantStatusCommand(
                tenantId,
                request.Status,
                request.Reason,
                request.ReasonCode,
                request.TicketId,
                actorUserId,
                request.ExpectedVersion,
                HttpContext.GetPlatformOperatorStamp()
            ),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : StatusCode(StatusOf(result.Error), result.Error);
    }

    /// <summary>
    /// Cierra la oficina (V2-F5-L09): motivo y reautenticación. Fija la ventana de exportación (90 días) y la purga
    /// (12 meses); no borra nada.
    /// </summary>
    [HttpPost("{tenantId:guid}/close")]
    [HasPermission(PlatformPermissions.TenantsClose)]
    [RequireRecentAuthentication(Minutes = 10)]
    [RateLimit("tenant.g.status_change")]
    [ProducesResponseType<PlatformTenantRetentionResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<Error>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<Error>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Close(Guid tenantId, [FromBody] CloseRequest request, CancellationToken ct)
    {
        if (!User.TryGetUserId(out var actorUserId))
            return Forbid();

        var result = await bus.InvokeAsync<Result<PlatformTenantRetentionResponse>>(
            new CloseTenantCommand(
                tenantId,
                request.Reason,
                request.ReasonCode,
                request.TicketId,
                actorUserId,
                request.ExpectedVersion,
                HttpContext.GetPlatformOperatorStamp()
            ),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : StatusCode(StatusOf(result.Error), result.Error);
    }

    /// <summary>Pospone la purga de una oficina cerrada por retención legal, con motivo.</summary>
    [HttpPost("{tenantId:guid}/purge/postpone")]
    [HasPermission(PlatformPermissions.TenantsRetentionManage)]
    [RateLimit("tenant.g.status_change")]
    [ProducesResponseType<PlatformTenantRetentionResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<Error>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<Error>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> PostponePurge(
        Guid tenantId,
        [FromBody] PostponePurgeRequest request,
        CancellationToken ct
    )
    {
        if (!User.TryGetUserId(out var actorUserId))
            return Forbid();

        var result = await bus.InvokeAsync<Result<PlatformTenantRetentionResponse>>(
            new PostponeTenantPurgeCommand(
                tenantId,
                AsUtc(request.PurgeScheduledAtUtc)!.Value,
                request.Reason,
                actorUserId,
                request.ExpectedVersion,
                HttpContext.GetPlatformOperatorStamp()
            ),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : StatusCode(StatusOf(result.Error), result.Error);
    }

    /// <summary>Informe de la purga (V2-F5-L10): estado por servicio, intentos y excepciones legales.</summary>
    [HttpGet("{tenantId:guid}/purge")]
    [HasPermission(PlatformPermissions.TenantsRead)]
    [RateLimit("tenant.f.list")]
    [ProducesResponseType<TenantPurgeReport>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> PurgeReport(Guid tenantId, CancellationToken ct)
    {
        var result = await bus.InvokeAsync<Result<TenantPurgeReport>>(new GetTenantPurgeReportQuery(tenantId), ct);
        return result.IsSuccess ? Ok(result.Value) : StatusCode(StatusOf(result.Error), result.Error);
    }

    [HttpGet("{tenantId:guid}/status-history")]
    [HasPermission(PlatformPermissions.TenantsRead)]
    [RateLimit("tenant.f.list")]
    [ProducesResponseType<IReadOnlyList<TenantStatusChangeResponse>>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> StatusHistory(Guid tenantId, CancellationToken ct)
    {
        var result = await bus.InvokeAsync<Result<IReadOnlyList<TenantStatusChangeResponse>>>(
            new GetTenantStatusHistoryQuery(tenantId),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : StatusCode(StatusOf(result.Error), result.Error);
    }

    // Fechas sin zona del query string se toman como UTC.
    private static DateTime? AsUtc(DateTime? value) =>
        value is not { } date ? null
        : date.Kind == DateTimeKind.Unspecified ? DateTime.SpecifyKind(date, DateTimeKind.Utc)
        : date.ToUniversalTime();

    // Conflictos de versión o de estado = 409 (la consola ofrece recargar); el resto según el mapa común.
    internal static int StatusOf(Error error) =>
        error.Code switch
        {
            "Tenant.VersionConflict"
            or "Tenant.StatusUnchanged"
            or "Tenant.Status"
            or "Tenant.NotClosed"
            or "Tenant.PurgeAlreadyRequested" => StatusCodes.Status409Conflict,
            "TenantPurge.NotFound" => StatusCodes.Status404NotFound,
            _ => error.ToHttpStatusCode(),
        };
}
