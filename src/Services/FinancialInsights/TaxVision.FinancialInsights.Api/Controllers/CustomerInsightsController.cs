using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Authorization;
using BuildingBlocks.Common;
using BuildingBlocks.Results;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.Csv;
using BuildingBlocks.Web.Identity;
using BuildingBlocks.Web.RateLimiting;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaxVision.FinancialInsights.Api.Results;
using TaxVision.FinancialInsights.Application.Imports;
using TaxVision.FinancialInsights.Application.Imports.Queries;
using TaxVision.FinancialInsights.Domain.Imports;
using Wolverine;

namespace TaxVision.FinancialInsights.Api.Controllers;

/// <summary>
/// Análisis por cliente para el staff: todas sus importaciones juntas, con totales y página calculados en el
/// servidor. Tenant y usuario salen SIEMPRE del JWT; la visibilidad por cliente la decide el handler.
/// </summary>
[ApiController]
[Authorize]
[Route("financial/customers/{customerId:guid}")]
[AllowActorTypes(ActorType.TenantEmployee, ActorType.TenantAdmin)]
public sealed class CustomerInsightsController(IMessageBus bus, IUserPermissionsSource permissions) : ControllerBase
{
    /// <summary>Filtros comunes del resumen y de la tabla. Lo que no se envía no filtra.</summary>
    public class MovementFilterRequest
    {
        public DateOnly? From { get; set; }
        public DateOnly? To { get; set; }
        public Guid? BatchId { get; set; }
        public Guid? DocumentId { get; set; }
        public string? Category { get; set; }
        public string? Direction { get; set; }
        public MovementReviewStatus? Status { get; set; }
        public string? Search { get; set; }
        public string? Currency { get; set; }

        /// <summary>Últimos 4 dígitos de la cuenta, o <c>unidentified</c>.</summary>
        public string? Account { get; set; }

        /// <summary><c>true</c>: solo los que también están en otro estado de cuenta; <c>false</c>: el resto.</summary>
        public bool? PossibleDuplicate { get; set; }

        public CustomerMovementFilter ToFilter() =>
            new(
                From,
                To,
                BatchId,
                DocumentId,
                Category,
                Direction,
                Status,
                Search,
                Currency,
                Account,
                PossibleDuplicate
            );
    }

    /// <summary>Filtros, orden y página de la tabla.</summary>
    public sealed class MovementPageRequest : MovementFilterRequest
    {
        public string? Sort { get; set; }
        public int Page { get; set; }
        public int PageSize { get; set; }
    }

    /// <summary>Filtros y orden del CSV.</summary>
    public sealed class MovementExportRequest : MovementFilterRequest
    {
        public string? Sort { get; set; }
    }

    // IA-08: los filtros (con el texto buscado) van en el cuerpo, no en la URL: la URL queda en logs e historial.
    [HttpPost("summary")]
    [HasPermission(FinancialInsightsPermissions.View)]
    [RateLimit("financial.f.customer_insights_read")]
    [ProducesResponseType<CustomerInsightsSummaryView>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Summary(
        Guid customerId,
        [FromBody] MovementFilterRequest filter,
        CancellationToken ct
    )
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out var userId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result<CustomerInsightsSummaryView>>(
            new GetCustomerInsightsSummaryQuery(
                tenantId,
                userId,
                customerId,
                await CanViewAllCustomers(ct),
                filter.ToFilter()
            ),
            ct
        );
        return Respond(result);
    }

    [HttpPost("movements/search")]
    [HasPermission(FinancialInsightsPermissions.View)]
    [RateLimit("financial.f.customer_insights_read")]
    [ProducesResponseType<PagedResult<FinancialMovementView>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Movements(
        Guid customerId,
        [FromBody] MovementPageRequest filter,
        CancellationToken ct
    )
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out var userId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result<PagedResult<FinancialMovementView>>>(
            new ListCustomerMovementsQuery(
                tenantId,
                userId,
                customerId,
                await CanViewAllCustomers(ct),
                filter.ToFilter(),
                filter.Sort,
                filter.Page,
                filter.PageSize
            ),
            ct
        );
        return Respond(result);
    }

    /// <summary>CSV con los mismos filtros y orden de la tabla. Incluye los excluidos, con su estado.</summary>
    [HttpPost("movements/export")]
    [HasPermission(FinancialInsightsPermissions.View)]
    // SP-35: exportar tiene permiso propio.
    [HasPermission(FinancialInsightsPermissions.MovementsExport)]
    [RateLimit("financial.h.customer_movements_export")]
    [ProducesResponseType<FileContentResult>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Export(
        Guid customerId,
        [FromBody] MovementExportRequest filter,
        CancellationToken ct
    )
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out var userId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result<CustomerMovementsExport>>(
            new ExportCustomerMovementsQuery(
                tenantId,
                userId,
                customerId,
                await CanViewAllCustomers(ct),
                filter.ToFilter(),
                filter.Sort
            ),
            ct
        );
        Response.Headers.CacheControl = "no-store";
        return result.IsSuccess
            ? File(CsvWriter.WriteWithBom(result.Value.Headers, result.Value.Rows), "text/csv", result.Value.FileName)
            : StatusCode(result.Error.ToFinancialHttpStatusCode(), result.Error);
    }

    // Visibilidad por asignación: con customers.view_all ve a todos los clientes del tenant.
    private Task<bool> CanViewAllCustomers(CancellationToken ct) =>
        permissions.HasPermissionAsync(User, CustomersPermissions.ViewAll, ct);

    private IActionResult Respond<T>(Result<T> result)
    {
        Response.Headers.CacheControl = "no-store";
        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToFinancialHttpStatusCode(), result.Error);
    }
}
