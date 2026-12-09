using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Authorization;
using BuildingBlocks.Results;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.Identity;
using BuildingBlocks.Web.RateLimiting;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaxVision.FinancialInsights.Api.Results;
using TaxVision.FinancialInsights.Application.Imports;
using TaxVision.FinancialInsights.Application.Imports.Commands;
using TaxVision.FinancialInsights.Application.Imports.Queries;
using TaxVision.FinancialInsights.Domain.Imports;
using Wolverine;

namespace TaxVision.FinancialInsights.Api.Controllers;

/// <summary>
/// Corrección de movimientos por el staff de la oficina. Tenant y usuario salen SIEMPRE del JWT; la visibilidad
/// por cliente la decide el handler. Los importes tienen ruta propia: el cuerpo de la ruta simple no los acepta.
/// </summary>
[ApiController]
[Authorize]
[Route("financial/movements")]
[AllowActorTypes(ActorType.TenantEmployee, ActorType.TenantAdmin)]
public sealed class FinancialMovementsController(IMessageBus bus, IUserPermissionsSource permissions) : ControllerBase
{
    public sealed record CorrectMovementRequest(
        long ExpectedVersion,
        string? Description,
        string? Category,
        MovementReviewStatus? Status,
        string? Reason
    );

    public sealed record CorrectMovementAmountRequest(
        long ExpectedVersion,
        string? Description,
        string? Category,
        MovementReviewStatus? Status,
        decimal? Amount,
        string? Direction,
        DateOnly? TransactionDate,
        string? Reason
    );

    public sealed record ReviewMovementsRequest(
        IReadOnlyList<Guid>? MovementIds,
        MovementReviewStatus Status,
        string? Reason
    );

    [HttpPatch("{movementId:guid}")]
    [HasPermission(FinancialInsightsPermissions.MovementsEdit)]
    [RateLimit("financial.i.movement_edit")]
    [ProducesResponseType<FinancialMovementView>(StatusCodes.Status200OK)]
    public Task<IActionResult> Correct(
        Guid movementId,
        [FromBody] CorrectMovementRequest request,
        CancellationToken ct
    ) =>
        Correct(
            movementId,
            request.ExpectedVersion,
            new MovementCorrection(request.Description, request.Category, request.Status, Reason: request.Reason),
            ct
        );

    [HttpPatch("{movementId:guid}/amount")]
    [HasPermission(FinancialInsightsPermissions.MovementsEdit)]
    [HasPermission(FinancialInsightsPermissions.MovementsEditAmounts)]
    [RateLimit("financial.i.movement_edit")]
    [ProducesResponseType<FinancialMovementView>(StatusCodes.Status200OK)]
    public Task<IActionResult> CorrectAmount(
        Guid movementId,
        [FromBody] CorrectMovementAmountRequest request,
        CancellationToken ct
    ) =>
        Correct(
            movementId,
            request.ExpectedVersion,
            new MovementCorrection(
                request.Description,
                request.Category,
                request.Status,
                request.Amount,
                request.Direction,
                request.TransactionDate,
                request.Reason
            ),
            ct
        );

    [HttpPost("review")]
    [HasPermission(FinancialInsightsPermissions.MovementsEdit)]
    [RateLimit("financial.i.movement_review")]
    [ProducesResponseType<IReadOnlyList<FinancialMovementView>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Review([FromBody] ReviewMovementsRequest request, CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out var userId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result<IReadOnlyList<FinancialMovementView>>>(
            new ReviewMovementsCommand(
                tenantId,
                userId,
                request.MovementIds,
                request.Status,
                request.Reason,
                await CanViewAllCustomers(ct)
            ),
            ct
        );
        return Respond(result);
    }

    /// <summary>Catálogo cerrado de categorías, en el orden en que se ofrece al elegir.</summary>
    [HttpGet("categories")]
    [HasPermission(FinancialInsightsPermissions.View)]
    [RateLimit("financial.f.movement_read")]
    [ProducesResponseType<IReadOnlyList<string>>(StatusCodes.Status200OK)]
    public IActionResult Categories() => Ok(MovementCategories.All);

    public sealed record CreateOfficeCategoryRequest(string? Name);

    /// <summary>Categorías propias de la oficina, además del catálogo. Se eligen a mano; la IA no las usa.</summary>
    [HttpGet("categories/office")]
    [HasPermission(FinancialInsightsPermissions.View)]
    [RateLimit("financial.f.movement_read")]
    [ProducesResponseType<IReadOnlyList<OfficeCategoryView>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> OfficeCategories(CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out _))
            return Unauthorized();

        Response.Headers.CacheControl = "no-store";
        return Ok(
            await bus.InvokeAsync<IReadOnlyList<OfficeCategoryView>>(new ListOfficeCategoriesQuery(tenantId), ct)
        );
    }

    [HttpPost("categories/office")]
    [HasPermission(FinancialInsightsPermissions.MovementsEdit)]
    [RateLimit("financial.i.movement_edit")]
    [ProducesResponseType<OfficeCategoryView>(StatusCodes.Status200OK)]
    public async Task<IActionResult> CreateOfficeCategory(
        [FromBody] CreateOfficeCategoryRequest request,
        CancellationToken ct
    )
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out var userId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result<OfficeCategoryView>>(
            new CreateOfficeCategoryCommand(tenantId, userId, request.Name),
            ct
        );
        return Respond(result);
    }

    /// <summary>Deja de ofrecerla. No se borra: los movimientos que la tienen la conservan.</summary>
    [HttpDelete("categories/office/{categoryId:guid}")]
    [HasPermission(FinancialInsightsPermissions.MovementsEdit)]
    [RateLimit("financial.i.movement_edit")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> ArchiveOfficeCategory(Guid categoryId, CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out var userId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result>(new ArchiveOfficeCategoryCommand(tenantId, userId, categoryId), ct);
        Response.Headers.CacheControl = "no-store";
        return result.IsSuccess ? NoContent() : StatusCode(result.Error.ToFinancialHttpStatusCode(), result.Error);
    }

    [HttpGet("{movementId:guid}/history")]
    [HasPermission(FinancialInsightsPermissions.View)]
    [RateLimit("financial.f.movement_read")]
    [ProducesResponseType<IReadOnlyList<FinancialMovementChangeView>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> History(Guid movementId, CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out var userId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result<IReadOnlyList<FinancialMovementChangeView>>>(
            new GetMovementHistoryQuery(tenantId, userId, movementId, await CanViewAllCustomers(ct)),
            ct
        );
        return Respond(result);
    }

    private async Task<IActionResult> Correct(
        Guid movementId,
        long expectedVersion,
        MovementCorrection correction,
        CancellationToken ct
    )
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out var userId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result<FinancialMovementView>>(
            new CorrectMovementCommand(
                tenantId,
                userId,
                movementId,
                expectedVersion,
                correction,
                await CanViewAllCustomers(ct)
            ),
            ct
        );
        return Respond(result);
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
