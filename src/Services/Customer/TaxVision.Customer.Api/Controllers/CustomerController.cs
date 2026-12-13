using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Authorization;
using BuildingBlocks.Common;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.Csv;
using BuildingBlocks.Web.Identity;
using BuildingBlocks.Web.RateLimiting;
using BuildingBlocks.Web.Results;
using BuildingBlocks.Web.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using TaxVision.Customer.Api.Requests;
using TaxVision.Customer.Application.Abstractions;
using TaxVision.Customer.Application.Customers;
using TaxVision.Customer.Application.Customers.Avatars;
using TaxVision.Customer.Application.Customers.Catalogs;
using TaxVision.Customer.Application.Customers.Commands.Activate;
using TaxVision.Customer.Application.Customers.Commands.AddAddress;
using TaxVision.Customer.Application.Customers.Commands.AddContactPoint;
using TaxVision.Customer.Application.Customers.Commands.AddRelation;
using TaxVision.Customer.Application.Customers.Commands.Archive;
using TaxVision.Customer.Application.Customers.Commands.AssignPreparer;
using TaxVision.Customer.Application.Customers.Commands.BulkAssign;
using TaxVision.Customer.Application.Customers.Commands.BulkChangeStatus;
using TaxVision.Customer.Application.Customers.Commands.Create;
using TaxVision.Customer.Application.Customers.Commands.Deactivate;
using TaxVision.Customer.Application.Customers.Commands.GrantAccess;
using TaxVision.Customer.Application.Customers.Commands.PortalCredentials;
using TaxVision.Customer.Application.Customers.Commands.PortalMfa;
using TaxVision.Customer.Application.Customers.Commands.PortalSessions;
using TaxVision.Customer.Application.Customers.Commands.Reactivate;
using TaxVision.Customer.Application.Customers.Commands.RemoveAddress;
using TaxVision.Customer.Application.Customers.Commands.RemoveContactPoint;
using TaxVision.Customer.Application.Customers.Commands.RemoveRelation;
using TaxVision.Customer.Application.Customers.Commands.RequestPortalInvitation;
using TaxVision.Customer.Application.Customers.Commands.RevealTaxIdentifier;
using TaxVision.Customer.Application.Customers.Commands.RevokeAccess;
using TaxVision.Customer.Application.Customers.Commands.SetCustomerFiscalProfile;
using TaxVision.Customer.Application.Customers.Commands.SetRelationFiscalProfile;
using TaxVision.Customer.Application.Customers.Commands.UnassignPreparer;
using TaxVision.Customer.Application.Customers.Commands.Update;
using TaxVision.Customer.Application.Customers.Commands.UpdateAddress;
using TaxVision.Customer.Application.Customers.Commands.UpdateContactPoint;
using TaxVision.Customer.Application.Customers.Commands.UpdateRelation;
using TaxVision.Customer.Application.Customers.Erasure;
using TaxVision.Customer.Application.Customers.Exports;
using TaxVision.Customer.Application.Customers.FiscalProfiles;
using TaxVision.Customer.Application.Customers.Queries;
using TaxVision.Customer.Application.Customers.Queries.CheckExists;
using TaxVision.Customer.Application.Customers.Queries.GetById;
using TaxVision.Customer.Application.Customers.Queries.OffboardingImpact;
using TaxVision.Customer.Application.Customers.Queries.Overview;
using TaxVision.Customer.Application.Customers.Queries.Search;
using TaxVision.Customer.Application.Customers.Queries.Work;
using TaxVision.Customer.Domain.Customers;
using Wolverine;

namespace TaxVision.Customer.Api.Controllers;

[ApiController]
[Route("customers")]
[Authorize]
public sealed class CustomerController(IMessageBus bus, IUserPermissionsSource permissions) : ControllerBase
{
    // ---------- POST /customers ----------
    [HttpPost]
    [HasPermission(CustomersPermissions.Manage)]
    [AllowActorTypes(ActorType.TenantEmployee, ActorType.TenantAdmin, ActorType.PlatformAdmin)]
    [RateLimit("customer.g.create")]
    [ProducesResponseType<CustomerResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Create([FromBody] CreateCustomerRequest body, CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out var userId))
            return Unauthorized();

        var cmd = new CreateCustomerCommand(
            tenantId,
            userId,
            body.Kind,
            body.FirstName,
            body.MiddleName,
            body.LastName,
            body.Prefix,
            body.Suffix,
            body.LegalName,
            body.BusinessStructure,
            body.Dba,
            body.FormationDate,
            body.PrincipalBusinessActivityId,
            body.DateOfBirth,
            body.OccupationId,
            body.PrimaryEmail,
            body.PrimaryPhone,
            body.Language,
            body.Overwrite,
            body.EmailEnabled,
            body.SmsEnabled
        );

        var result = await bus.InvokeAsync<Result<CustomerResponse>>(cmd, ct);

        return result.IsSuccess
            ? Created($"/customers/{result.Value.Id}", result.Value)
            : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    // ---------- GET /customers ----------
    // Listado/filtros. `term` se acepta solo por compatibilidad (pestañas con un bundle viejo): el
    // CRM busca por POST /customers/search para que el término no quede en los logs de URL.
    [HttpGet]
    [HasPermission(CustomersPermissions.View)]
    [AllowActorTypes(ActorType.TenantEmployee, ActorType.TenantAdmin, ActorType.PlatformAdmin)]
    [RateLimit("customer.h.search")]
    [ProducesResponseType<PagedResult<CustomerSummaryResponse>>(StatusCodes.Status200OK)]
    public async Task<ActionResult<PagedResult<CustomerSummaryResponse>>> Search(
        [FromQuery] string? term = null,
        [FromQuery] CustomerStatusFilter status = CustomerStatusFilter.Active,
        [FromQuery] int page = 1,
        [FromQuery] int size = 20,
        [FromQuery] CustomerKind? kind = null,
        [FromQuery] CustomerSortField sort = CustomerSortField.Name,
        [FromQuery] CustomerSortDirection dir = CustomerSortDirection.Asc,
        [FromQuery] Guid? preparerUserId = null,
        [FromQuery] Guid? assignedUserId = null,
        CancellationToken ct = default
    )
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out var userId))
            return Unauthorized();

        var search = new SearchCustomersRequest(
            term,
            status,
            page,
            size,
            kind,
            sort,
            dir,
            preparerUserId,
            assignedUserId
        );
        if (!await CanFilterByStaffAsync(search, userId, ct))
            return StatusCode(StatusCodes.Status403Forbidden, CustomerWorkErrors.OtherUserForbidden);
        var result = await RunSearchAsync(tenantId, userId, search, ct);

        // ETag/If-None-Match: el navegador revalida barato (304 sin cuerpo) cuando el directorio no
        // cambió. `private, no-cache` = cachea por-usuario pero siempre revalida. Weak ETag: refleja
        // el contenido devuelto (ids/estado/nombre/…), no la representación byte a byte.
        var etag = WeakETag(result);
        Response.Headers.CacheControl = "private, no-cache";
        Response.Headers.ETag = etag;
        if (Request.Headers.IfNoneMatch.Contains(etag))
            return StatusCode(StatusCodes.Status304NotModified);

        return Ok(result);
    }

    // ---------- POST /customers/search ----------
    // Misma búsqueda que GET /customers con el término en el cuerpo. Sin ETag (un POST no se
    // revalida) y `no-store`: el resultado lleva PII y no debe quedar en caches intermedios.
    [HttpPost("search")]
    [HasPermission(CustomersPermissions.View)]
    [AllowActorTypes(ActorType.TenantEmployee, ActorType.TenantAdmin, ActorType.PlatformAdmin)]
    [RateLimit("customer.h.search")]
    [ProducesResponseType<PagedResult<CustomerSummaryResponse>>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<PagedResult<CustomerSummaryResponse>>> SearchByBody(
        [FromBody] SearchCustomersRequest body,
        CancellationToken ct
    )
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out var userId))
            return Unauthorized();
        if (!await CanFilterByStaffAsync(body, userId, ct))
            return StatusCode(StatusCodes.Status403Forbidden, CustomerWorkErrors.OtherUserForbidden);

        var result = await RunSearchAsync(tenantId, userId, body, ct);
        Response.Headers.CacheControl = "no-store";
        return Ok(result);
    }

    // Filtrar por otra persona muestra su cartera: exige users.work.view (por uno mismo, no).
    private async Task<bool> CanFilterByStaffAsync(SearchCustomersRequest search, Guid userId, CancellationToken ct) =>
        CustomerStaffFilter.From(search.PreparerUserId, search.AssignedUserId)?.TargetsOtherThan(userId) != true
        || await permissions.HasPermissionAsync(User, UserManagementPermissions.UsersWorkView, ct);

    private async Task<PagedResult<CustomerSummaryResponse>> RunSearchAsync(
        Guid tenantId,
        Guid userId,
        SearchCustomersRequest search,
        CancellationToken ct
    )
    {
        var canViewAll = await permissions.HasPermissionAsync(User, CustomersPermissions.ViewAll, ct);
        return await bus.InvokeAsync<PagedResult<CustomerSummaryResponse>>(
            new SearchCustomersQuery(
                tenantId,
                search.Term,
                search.Status,
                search.Page,
                search.Size,
                userId,
                canViewAll,
                search.Kind,
                search.Sort,
                search.Dir,
                CustomerStaffFilter.From(search.PreparerUserId, search.AssignedUserId)
            ),
            ct
        );
    }

    /// <summary>Weak ETag estable del contenido de una respuesta (SHA-256 del JSON canónico).</summary>
    private static string WeakETag(object payload)
    {
        var json = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(payload);
        var hash = System.Security.Cryptography.SHA256.HashData(json);
        return $"W/\"{Convert.ToHexString(hash)}\"";
    }

    // ---------- GET /customers/overview ----------
    [HttpGet("overview")]
    [HasPermission(CustomersPermissions.View)]
    [AllowActorTypes(ActorType.TenantEmployee, ActorType.TenantAdmin, ActorType.PlatformAdmin)]
    [RateLimit("customer.h.search")]
    [ProducesResponseType<CustomerDirectoryOverviewResponse>(StatusCodes.Status200OK)]
    public async Task<ActionResult<CustomerDirectoryOverviewResponse>> Overview(
        [FromQuery] int months = 6,
        CancellationToken ct = default
    )
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out var userId))
            return Unauthorized();

        var canViewAll = await permissions.HasPermissionAsync(User, CustomersPermissions.ViewAll, ct);
        var result = await bus.InvokeAsync<CustomerDirectoryOverviewResponse>(
            new CustomerOverviewQuery(tenantId, months, userId, canViewAll),
            ct
        );
        return Ok(result);
    }

    // ---------- GET /customers/offboarding-impact/{userId} ----------
    // Pre-flight (punto 3.2): clientes que toca el retiro de este empleado (primary, accesos extra, archivados).
    [HttpGet("offboarding-impact/{userId:guid}")]
    [HasPermission(UserManagementPermissions.UsersManage)]
    [AllowActorTypes(ActorType.TenantEmployee, ActorType.TenantAdmin, ActorType.PlatformAdmin)]
    [RateLimit("customer.f.get")]
    [ProducesResponseType<OffboardingImpactResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> OffboardingImpact(Guid userId, CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out _))
            return Unauthorized();

        var result = await bus.InvokeAsync<OffboardingImpactResponse>(new OffboardingImpactQuery(tenantId, userId), ct);
        return Ok(result);
    }

    // ---------- GET /customers/check-exists ----------
    [HttpGet("check-exists")]
    [HasPermission(CustomersPermissions.View)]
    [AllowActorTypes(ActorType.TenantEmployee, ActorType.TenantAdmin, ActorType.PlatformAdmin)]
    [RateLimit("customer.f.check_exists")]
    [ProducesResponseType<CustomerExistsResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> CheckExists(
        [FromQuery] string? email,
        [FromQuery] string? taxIdentifier,
        CancellationToken ct
    )
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out _))
            return Unauthorized();

        if (string.IsNullOrWhiteSpace(email) && string.IsNullOrWhiteSpace(taxIdentifier))
            return BadRequest(new Error("Check.NoCriteria", "At least email or taxIdentifier is required."));

        var result = await bus.InvokeAsync<CustomerExistsResponse>(
            new CheckCustomerExistsQuery(tenantId, email, taxIdentifier),
            ct
        );
        return Ok(result);
    }

    // ---------- GET /customers/{id} ----------
    [HttpGet("{id:guid}")]
    [HasPermission(CustomersPermissions.View)]
    [AllowActorTypes(ActorType.TenantEmployee, ActorType.TenantAdmin, ActorType.PlatformAdmin)]
    [RateLimit("customer.f.get")]
    [ProducesResponseType<CustomerDetailResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetById(
        Guid id,
        [FromServices] ICustomerAuditWriter audit,
        [FromServices] IUnitOfWork unitOfWork,
        CancellationToken ct
    )
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out var userId))
            return Unauthorized();

        var canViewAll = await permissions.HasPermissionAsync(User, CustomersPermissions.ViewAll, ct);
        var result = await bus.InvokeAsync<Result<CustomerDetailResponse>>(
            new GetCustomerByIdQuery(tenantId, id, userId, canViewAll),
            ct
        );

        if (result.IsSuccess)
        {
            // SP-35: queda quién abrió la ficha; sin copiar sus datos.
            await CustomerRecordViewAudit.RecordAsync(
                audit,
                unitOfWork,
                tenantId,
                userId,
                id,
                HttpContext.Connection.RemoteIpAddress?.ToString(),
                Request.Headers.UserAgent.ToString(),
                HttpContext.TraceIdentifier,
                DateTime.UtcNow,
                ct
            );
            return Ok(result.Value);
        }
        if (result.Error.Code == "Customer.NotFound")
            return NotFound(result.Error);
        return StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    // ---------- GET /customers/occupations ----------
    /// <summary>Catálogo curado de ocupaciones para el selector del formulario de cliente (global, no por tenant).</summary>
    [HttpGet("occupations")]
    [HasPermission(CustomersPermissions.View)]
    [AllowActorTypes(ActorType.TenantEmployee, ActorType.TenantAdmin, ActorType.PlatformAdmin)]
    [RateLimit("customer.f.get")]
    [ProducesResponseType<IReadOnlyList<OccupationResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetOccupations([FromQuery] string? q, CancellationToken ct)
    {
        var result = await bus.InvokeAsync<Result<IReadOnlyList<OccupationResponse>>>(new ListOccupationsQuery(q), ct);
        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    // ---------- GET /customers/business-activities ----------
    /// <summary>Catálogo curado de actividades NAICS para el selector del formulario de empresa (global).</summary>
    [HttpGet("business-activities")]
    [HasPermission(CustomersPermissions.View)]
    [AllowActorTypes(ActorType.TenantEmployee, ActorType.TenantAdmin, ActorType.PlatformAdmin)]
    [RateLimit("customer.f.get")]
    [ProducesResponseType<IReadOnlyList<BusinessActivityResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetBusinessActivities([FromQuery] string? q, CancellationToken ct)
    {
        var result = await bus.InvokeAsync<Result<IReadOnlyList<BusinessActivityResponse>>>(
            new ListBusinessActivitiesQuery(q),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    // ---------- PATCH /customers/{id} ----------
    [HttpPatch("{id:guid}")]
    [HasPermission(CustomersPermissions.Manage)]
    [AllowActorTypes(ActorType.TenantEmployee, ActorType.TenantAdmin, ActorType.PlatformAdmin)]
    [RateLimit("customer.g.write")]
    [ProducesResponseType<CustomerResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Update(Guid id, [FromBody] UpdateCustomerRequest body, CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out var userId))
            return Unauthorized();

        var canViewAll = await permissions.HasPermissionAsync(User, CustomersPermissions.ViewAll, ct);

        var cmd = new UpdateCustomerCommand(
            tenantId,
            id,
            userId,
            body.Language,
            body.OccupationId,
            body.PrimaryEmail,
            body.PrimaryPhone,
            body.FirstName,
            body.MiddleName,
            body.LastName,
            body.Prefix,
            body.Suffix,
            body.DateOfBirth,
            body.LegalName,
            body.Dba,
            body.BusinessStructure,
            body.FormationDate,
            body.PrincipalBusinessActivityId,
            canViewAll,
            body.EmailEnabled,
            body.SmsEnabled
        );

        var result = await bus.InvokeAsync<Result<CustomerResponse>>(cmd, ct);

        if (result.IsSuccess)
            return Ok(result.Value);
        if (result.Error.Code == "Customer.NotFound")
            return NotFound(result.Error);
        return StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    // ============== Foto de perfil ==============

    // El preparador pone o cambia la foto del cliente (decisión del dueño). 202 "processing": se ve
    // cuando el antivirus la aprueba. Misma visibilidad por asignación que el resto de escrituras.
    [HttpPut("{id:guid}/avatar")]
    [HasPermission(CustomersPermissions.Manage)]
    [AllowActorTypes(ActorType.TenantEmployee, ActorType.TenantAdmin, ActorType.PlatformAdmin)]
    [RateLimit("customer.g.write")]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(AvatarUpload.MaxRequestBytes)]
    [RequestFormLimits(MultipartBodyLengthLimit = AvatarUpload.MaxRequestBytes)]
    [ProducesResponseType<UploadCustomerAvatarResponse>(StatusCodes.Status202Accepted)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<Error>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<Error>(StatusCodes.Status413PayloadTooLarge)]
    public async Task<IActionResult> UploadAvatar(Guid id, IFormFile? file, CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out var userId))
            return Unauthorized();

        var content = await AvatarUpload.ReadAsync(file, ct);
        if (content.IsFailure)
            return StatusCode(content.Error.ToHttpStatusCode(), content.Error);

        var canViewAll = await permissions.HasPermissionAsync(User, CustomersPermissions.ViewAll, ct);
        var result = await bus.InvokeAsync<Result<UploadCustomerAvatarResponse>>(
            new UploadCustomerAvatarCommand(
                tenantId,
                id,
                userId,
                CustomerAvatarCaller.Staff,
                canViewAll,
                content.Value
            ),
            ct
        );

        if (result.IsSuccess)
            return Accepted(result.Value);
        if (result.Error.Code == "Customer.NotFound")
            return NotFound(result.Error);
        return StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    [HttpDelete("{id:guid}/avatar")]
    [HasPermission(CustomersPermissions.Manage)]
    [AllowActorTypes(ActorType.TenantEmployee, ActorType.TenantAdmin, ActorType.PlatformAdmin)]
    [RateLimit("customer.g.write")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<Error>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> RemoveAvatar(Guid id, CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out var userId))
            return Unauthorized();

        var canViewAll = await permissions.HasPermissionAsync(User, CustomersPermissions.ViewAll, ct);
        var result = await bus.InvokeAsync<Result>(
            new RemoveCustomerAvatarCommand(tenantId, id, userId, CustomerAvatarCaller.Staff, canViewAll),
            ct
        );

        if (result.IsSuccess)
            return NoContent();
        if (result.Error.Code == "Customer.NotFound")
            return NotFound(result.Error);
        return StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    // ============== Addresses ==============

    [HttpPost("{id:guid}/addresses")]
    [HasPermission(CustomersPermissions.Manage)]
    [AllowActorTypes(ActorType.TenantEmployee, ActorType.TenantAdmin, ActorType.PlatformAdmin)]
    [RateLimit("customer.g.write")]
    [ProducesResponseType<AddressResponse>(StatusCodes.Status201Created)]
    public async Task<IActionResult> AddAddress(Guid id, [FromBody] AddAddressRequest body, CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out var userId))
            return Unauthorized();

        var canViewAll = await permissions.HasPermissionAsync(User, CustomersPermissions.ViewAll, ct);

        var cmd = new AddAddressCommand(
            tenantId,
            id,
            userId,
            body.Kind,
            body.Line1,
            body.Line2,
            body.City,
            body.Region,
            body.PostalCode,
            body.CountryCode,
            body.IsPrimary,
            canViewAll
        );

        var result = await bus.InvokeAsync<Result<AddressResponse>>(cmd, ct);

        return result.IsSuccess
            ? Created($"/customers/{id}/addresses/{result.Value.Id}", result.Value)
            : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    [HttpPatch("{id:guid}/addresses/{addressId:guid}")]
    [HasPermission(CustomersPermissions.Manage)]
    [AllowActorTypes(ActorType.TenantEmployee, ActorType.TenantAdmin, ActorType.PlatformAdmin)]
    [RateLimit("customer.g.write")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<Error>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> UpdateAddress(
        Guid id,
        Guid addressId,
        [FromBody] UpdateAddressRequest body,
        CancellationToken ct
    )
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out var userId))
            return Unauthorized();

        var canViewAll = await permissions.HasPermissionAsync(User, CustomersPermissions.ViewAll, ct);

        var cmd = new UpdateAddressCommand(
            tenantId,
            id,
            addressId,
            userId,
            body.Kind,
            body.Line1,
            body.Line2,
            body.City,
            body.Region,
            body.PostalCode,
            body.CountryCode,
            body.IsPrimary,
            canViewAll
        );

        var result = await bus.InvokeAsync<Result>(cmd, ct);
        if (result.IsSuccess)
            return NoContent();
        if (result.Error.Code is "Customer.NotFound" or "Customer.AddressNotFound")
            return NotFound(result.Error);
        return StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    [HttpDelete("{id:guid}/addresses/{addressId:guid}")]
    [HasPermission(CustomersPermissions.Manage)]
    [AllowActorTypes(ActorType.TenantEmployee, ActorType.TenantAdmin, ActorType.PlatformAdmin)]
    [RateLimit("customer.g.write")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<Error>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> RemoveAddress(Guid id, Guid addressId, CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out var userId))
            return Unauthorized();

        var canViewAll = await permissions.HasPermissionAsync(User, CustomersPermissions.ViewAll, ct);

        var result = await bus.InvokeAsync<Result>(
            new RemoveAddressCommand(tenantId, id, addressId, userId, canViewAll),
            ct
        );

        if (result.IsSuccess)
            return NoContent();
        if (result.Error.Code is "Customer.NotFound" or "Customer.AddressNotFound")
            return NotFound(result.Error);
        return StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    // ============== Contact points ==============

    [HttpPost("{id:guid}/contact-points")]
    [HasPermission(CustomersPermissions.Manage)]
    [AllowActorTypes(ActorType.TenantEmployee, ActorType.TenantAdmin, ActorType.PlatformAdmin)]
    [RateLimit("customer.g.write")]
    [ProducesResponseType<ContactPointResponse>(StatusCodes.Status201Created)]
    public async Task<IActionResult> AddContactPoint(
        Guid id,
        [FromBody] AddContactPointRequest body,
        CancellationToken ct
    )
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out var userId))
            return Unauthorized();

        var canViewAll = await permissions.HasPermissionAsync(User, CustomersPermissions.ViewAll, ct);

        var cmd = new AddContactPointCommand(
            tenantId,
            id,
            userId,
            body.Type,
            body.Value,
            body.Label,
            body.IsPrimary,
            canViewAll
        );

        var result = await bus.InvokeAsync<Result<ContactPointResponse>>(cmd, ct);

        return result.IsSuccess
            ? Created($"/customers/{id}/contact-points/{result.Value.Id}", result.Value)
            : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    [HttpPatch("{id:guid}/contact-points/{contactPointId:guid}")]
    [HasPermission(CustomersPermissions.Manage)]
    [AllowActorTypes(ActorType.TenantEmployee, ActorType.TenantAdmin, ActorType.PlatformAdmin)]
    [RateLimit("customer.g.write")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<Error>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> UpdateContactPoint(
        Guid id,
        Guid contactPointId,
        [FromBody] UpdateContactPointRequest body,
        CancellationToken ct
    )
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out var userId))
            return Unauthorized();

        var canViewAll = await permissions.HasPermissionAsync(User, CustomersPermissions.ViewAll, ct);

        var cmd = new UpdateContactPointCommand(
            tenantId,
            id,
            contactPointId,
            userId,
            body.Type,
            body.Value,
            body.Label,
            body.IsPrimary,
            canViewAll
        );

        var result = await bus.InvokeAsync<Result>(cmd, ct);
        if (result.IsSuccess)
            return NoContent();
        if (result.Error.Code is "Customer.NotFound" or "Customer.ContactPointNotFound")
            return NotFound(result.Error);
        return StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    [HttpDelete("{id:guid}/contact-points/{contactPointId:guid}")]
    [HasPermission(CustomersPermissions.Manage)]
    [AllowActorTypes(ActorType.TenantEmployee, ActorType.TenantAdmin, ActorType.PlatformAdmin)]
    [RateLimit("customer.g.write")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<Error>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> RemoveContactPoint(Guid id, Guid contactPointId, CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out var userId))
            return Unauthorized();

        var canViewAll = await permissions.HasPermissionAsync(User, CustomersPermissions.ViewAll, ct);

        var result = await bus.InvokeAsync<Result>(
            new RemoveContactPointCommand(tenantId, id, contactPointId, userId, canViewAll),
            ct
        );

        if (result.IsSuccess)
            return NoContent();
        if (result.Error.Code is "Customer.NotFound" or "Customer.ContactPointNotFound")
            return NotFound(result.Error);
        return StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    // ============== Relations ==============

    [HttpPost("{id:guid}/relations")]
    [HasPermission(CustomersPermissions.Manage)]
    [AllowActorTypes(ActorType.TenantEmployee, ActorType.TenantAdmin, ActorType.PlatformAdmin)]
    [RateLimit("customer.g.write")]
    [ProducesResponseType<RelationResponse>(StatusCodes.Status201Created)]
    public async Task<IActionResult> AddRelation(Guid id, [FromBody] AddRelationRequest body, CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out var userId))
            return Unauthorized();

        var canViewAll = await permissions.HasPermissionAsync(User, CustomersPermissions.ViewAll, ct);

        var cmd = new AddRelationCommand(
            tenantId,
            id,
            userId,
            body.RelationshipKind,
            body.Purposes,
            body.FirstName,
            body.LastName,
            body.MiddleName,
            body.Prefix,
            body.Suffix,
            body.PrimaryEmail,
            body.PrimaryPhone,
            body.DateOfBirth,
            body.AddressLine1,
            body.AddressLine2,
            body.AddressCity,
            body.AddressRegion,
            body.AddressPostalCode,
            body.AddressCountryCode,
            canViewAll
        );

        var result = await bus.InvokeAsync<Result<RelationResponse>>(cmd, ct);

        return result.IsSuccess
            ? Created($"/customers/{id}/relations/{result.Value.Id}", result.Value)
            : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    [HttpPatch("{id:guid}/relations/{relationId:guid}")]
    [HasPermission(CustomersPermissions.Manage)]
    [AllowActorTypes(ActorType.TenantEmployee, ActorType.TenantAdmin, ActorType.PlatformAdmin)]
    [RateLimit("customer.g.write")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<Error>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> UpdateRelation(
        Guid id,
        Guid relationId,
        [FromBody] UpdateRelationRequest body,
        CancellationToken ct
    )
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out var userId))
            return Unauthorized();

        var canViewAll = await permissions.HasPermissionAsync(User, CustomersPermissions.ViewAll, ct);

        var cmd = new UpdateRelationCommand(
            tenantId,
            id,
            relationId,
            userId,
            body.RelationshipKind,
            body.Purposes,
            body.FirstName,
            body.LastName,
            body.MiddleName,
            body.Prefix,
            body.Suffix,
            body.PrimaryEmail,
            body.PrimaryPhone,
            body.DateOfBirth,
            body.AddressLine1,
            body.AddressLine2,
            body.AddressCity,
            body.AddressRegion,
            body.AddressPostalCode,
            body.AddressCountryCode,
            canViewAll
        );

        var result = await bus.InvokeAsync<Result>(cmd, ct);
        if (result.IsSuccess)
            return NoContent();
        if (result.Error.Code is "Customer.NotFound" or "Customer.RelationNotFound")
            return NotFound(result.Error);
        return StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    [HttpDelete("{id:guid}/relations/{relationId:guid}")]
    [HasPermission(CustomersPermissions.Manage)]
    [AllowActorTypes(ActorType.TenantEmployee, ActorType.TenantAdmin, ActorType.PlatformAdmin)]
    [RateLimit("customer.g.write")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<Error>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> RemoveRelation(Guid id, Guid relationId, CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out var userId))
            return Unauthorized();

        var canViewAll = await permissions.HasPermissionAsync(User, CustomersPermissions.ViewAll, ct);

        var result = await bus.InvokeAsync<Result>(
            new RemoveRelationCommand(tenantId, id, relationId, userId, canViewAll),
            ct
        );

        if (result.IsSuccess)
            return NoContent();
        if (result.Error.Code is "Customer.NotFound" or "Customer.RelationNotFound")
            return NotFound(result.Error);
        return StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    // ============== Status transitions ==============

    [HttpPost("{id:guid}/archive")]
    [HasPermission(CustomersPermissions.Manage)]
    [AllowActorTypes(ActorType.TenantAdmin, ActorType.PlatformAdmin)]
    [RateLimit("customer.g.write")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Archive(Guid id, CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out var userId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result>(new ArchiveCustomerCommand(tenantId, id, userId), ct);

        if (result.IsSuccess)
            return NoContent();
        if (result.Error.Code == "Customer.NotFound")
            return NotFound(result.Error);
        return StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    // ============== PB-07: Delete client ==============

    // ¿Se puede borrar hoy? Motivo y fecha de cada bloqueo (§6107 o legal hold).
    [HttpGet("{id:guid}/erasure/eligibility")]
    [HasPermission(CustomersPermissions.Manage)]
    [AllowActorTypes(ActorType.TenantAdmin)]
    [DenyPlatformAdmin]
    [RateLimit("customer.f.get")]
    [ProducesResponseType<CustomerErasureEligibilityResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<Error>(StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> GetErasureEligibility(Guid id, CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out _))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result<CustomerErasureEligibilityResponse>>(
            new GetCustomerErasureEligibilityQuery(tenantId, id),
            ct
        );
        if (result.IsSuccess)
            return Ok(result.Value);
        if (result.Error.Code == "Customer.NotFound")
            return NotFound(result.Error);
        return StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    /// <summary>
    /// "Delete client": quita los datos personales del cliente en todos los servicios. Solo el administrador, con
    /// reautenticación reciente. 409 si hay una declaración en plazo de §6107 o un legal hold.
    /// </summary>
    [HttpPost("{id:guid}/erasure")]
    [HasPermission(CustomersPermissions.Manage)]
    [AllowActorTypes(ActorType.TenantAdmin)]
    [DenyPlatformAdmin]
    [RequireRecentAuthentication]
    [RateLimit("customer.g.write")]
    [ProducesResponseType<CustomerErasureResponse>(StatusCodes.Status202Accepted)]
    [ProducesResponseType<Error>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<Error>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<Error>(StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> Erase(
        Guid id,
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] EraseCustomerRequest? body,
        CancellationToken ct
    )
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out var userId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result<CustomerErasureResponse>>(
            new EraseCustomerCommand(tenantId, id, userId, body?.PrivacyRequestId),
            ct
        );
        if (result.IsSuccess)
            return Accepted($"/customers/{id}/erasure", result.Value);
        if (result.Error.Code is "Customer.NotFound" or "PrivacyRequest.NotFound")
            return NotFound(result.Error);
        return StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    // Avance del borrado: qué servicios ya confirmaron.
    [HttpGet("{id:guid}/erasure")]
    [HasPermission(CustomersPermissions.Manage)]
    [AllowActorTypes(ActorType.TenantAdmin)]
    [DenyPlatformAdmin]
    [RateLimit("customer.f.get")]
    [ProducesResponseType<CustomerErasureResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetErasure(Guid id, CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out _))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result<CustomerErasureResponse>>(
            new GetCustomerErasureQuery(tenantId, id),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : NotFound(result.Error);
    }

    // Vuelve a pedir el borrado a los servicios que no confirmaron.
    [HttpPost("{id:guid}/erasure/retry")]
    [HasPermission(CustomersPermissions.Manage)]
    [AllowActorTypes(ActorType.TenantAdmin)]
    [DenyPlatformAdmin]
    [RateLimit("customer.g.write")]
    [ProducesResponseType<CustomerErasureResponse>(StatusCodes.Status202Accepted)]
    [ProducesResponseType<Error>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<Error>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> RetryErasure(Guid id, CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out _))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result<CustomerErasureResponse>>(
            new RetryCustomerErasureCommand(tenantId, id),
            ct
        );
        if (result.IsSuccess)
            return Accepted($"/customers/{id}/erasure", result.Value);
        if (result.Error.Code == "Customer.Erasure.NotFound")
            return NotFound(result.Error);
        return StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    [HttpPost("{id:guid}/reactivate")]
    [HasPermission(CustomersPermissions.Manage)]
    [AllowActorTypes(ActorType.TenantAdmin, ActorType.PlatformAdmin)]
    [RateLimit("customer.g.write")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<Error>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Reactivate(Guid id, CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out var userId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result>(new ReactivateCustomerCommand(tenantId, id, userId), ct);

        if (result.IsSuccess)
            return NoContent();
        if (result.Error.Code == "Customer.NotFound")
            return NotFound(result.Error);
        return StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    [HttpPost("{id:guid}/deactivate")]
    [HasPermission(CustomersPermissions.Manage)]
    [AllowActorTypes(ActorType.TenantAdmin, ActorType.PlatformAdmin)]
    [RateLimit("customer.g.write")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<Error>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Deactivate(Guid id, CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out var userId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result>(new DeactivateCustomerCommand(tenantId, id, userId), ct);

        if (result.IsSuccess)
            return NoContent();
        if (result.Error.Code == "Customer.NotFound")
            return NotFound(result.Error);
        return StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    [HttpPost("{id:guid}/activate")]
    [HasPermission(CustomersPermissions.Manage)]
    [AllowActorTypes(ActorType.TenantAdmin, ActorType.PlatformAdmin)]
    [RateLimit("customer.g.write")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<Error>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Activate(Guid id, CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out var userId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result>(new ActivateCustomerCommand(tenantId, id, userId), ct);

        if (result.IsSuccess)
            return NoContent();
        if (result.Error.Code == "Customer.NotFound")
            return NotFound(result.Error);
        return StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    // ============== Preparer asignado ==============

    [HttpPut("{id:guid}/preparer")]
    [HasPermission(CustomersPermissions.PreparerManage)]
    [AllowActorTypes(ActorType.TenantEmployee, ActorType.TenantAdmin, ActorType.PlatformAdmin)]
    [RateLimit("customer.g.write")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<Error>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> AssignPreparer(
        Guid id,
        [FromBody] AssignPreparerRequest body,
        CancellationToken ct
    )
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out var userId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result>(
            new AssignPreparerCommand(tenantId, id, body.PreparerUserId, userId),
            ct
        );

        if (result.IsSuccess)
            return NoContent();
        if (result.Error.Code == "Customer.NotFound")
            return NotFound(result.Error);
        return StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    [HttpDelete("{id:guid}/preparer")]
    [HasPermission(CustomersPermissions.PreparerManage)]
    [AllowActorTypes(ActorType.TenantEmployee, ActorType.TenantAdmin, ActorType.PlatformAdmin)]
    [RateLimit("customer.g.write")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<Error>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> UnassignPreparer(Guid id, CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out var userId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result>(new UnassignPreparerCommand(tenantId, id, userId), ct);

        if (result.IsSuccess)
            return NoContent();
        if (result.Error.Code is "Customer.NotFound" or "Customer.NoPreparerAssigned")
            return NotFound(result.Error);
        return StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    // ============== Asignaciones adicionales (acceso por cliente, M:N) ==============

    // Da acceso a un cliente a otro miembro del staff (sin hacerlo primary). Solo admin reparte clientes.
    [HttpPost("{id:guid}/assignees")]
    [HasPermission(CustomersPermissions.PreparerManage)]
    [AllowActorTypes(ActorType.TenantAdmin, ActorType.PlatformAdmin)]
    [RateLimit("customer.g.write")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<Error>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> GrantAccess(
        Guid id,
        [FromBody] GrantCustomerAccessRequest body,
        CancellationToken ct
    )
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out var userId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result>(
            new GrantCustomerAccessCommand(tenantId, id, body.UserId, userId),
            ct
        );

        if (result.IsSuccess)
            return NoContent();
        if (result.Error.Code == "Customer.NotFound")
            return NotFound(result.Error);
        return StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    // Revoca el acceso de un miembro del staff a un cliente.
    [HttpDelete("{id:guid}/assignees/{assigneeUserId:guid}")]
    [HasPermission(CustomersPermissions.PreparerManage)]
    [AllowActorTypes(ActorType.TenantAdmin, ActorType.PlatformAdmin)]
    [RateLimit("customer.g.write")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<Error>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> RevokeAccess(Guid id, Guid assigneeUserId, CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out var userId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result>(
            new RevokeCustomerAccessCommand(tenantId, id, assigneeUserId, userId),
            ct
        );

        if (result.IsSuccess)
            return NoContent();
        if (result.Error.Code is "Customer.NotFound" or "Customer.NotAssigned")
            return NotFound(result.Error);
        return StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    // Reparto masivo: asigna UN usuario a MUCHOS clientes de un tirón (set-based, tope por request).
    [HttpPost("assignees/bulk")]
    [HasPermission(CustomersPermissions.PreparerManage)]
    [AllowActorTypes(ActorType.TenantAdmin, ActorType.PlatformAdmin)]
    [RateLimit("customer.i.bulk_status_change")]
    [ProducesResponseType<BulkAssignResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> BulkAssign([FromBody] BulkAssignCustomersRequest body, CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out var userId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result<BulkAssignResponse>>(
            new BulkAssignCustomersCommand(tenantId, body.UserId, body.CustomerIds, userId),
            ct
        );

        if (result.IsSuccess)
            return Ok(result.Value);
        return StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    // ============== Bulk status transitions ==============

    // "{statusAction}", no "{action}" — el token "action" es un route value reservado por MVC
    // para selección de acción (se auto-puebla con el nombre del método C#, "BulkStatusChange",
    // en vez de bindear al parámetro homónimo del método), así que ninguna URL real
    // ("bulk/activate", "bulk/archive"...) matcheaba nunca esta ruta — bug real pre-existente,
    // encontrado al escribir el test de integración de Fase 4.1 (nunca se pudo invocar este
    // endpoint desde que se implementó). Renombrar el token rompe la colisión con la convención.
    [HttpPost("bulk/{statusAction}")]
    [HasPermission(CustomersPermissions.Manage)]
    [AllowActorTypes(ActorType.TenantAdmin, ActorType.PlatformAdmin)]
    [RateLimit("customer.i.bulk_status_change")]
    [ProducesResponseType<BulkStatusActionResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> BulkStatusChange(
        string statusAction,
        [FromBody] BulkStatusActionRequest body,
        CancellationToken ct
    )
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out var userId))
            return Unauthorized();

        if (!Enum.TryParse<BulkStatusAction>(statusAction, ignoreCase: true, out var parsedAction))
            return BadRequest(
                new Error(
                    "Bulk.UnknownAction",
                    $"Action must be one of: archive, reactivate, activate, deactivate. Got '{statusAction}'."
                )
            );

        var result = await bus.InvokeAsync<Result<BulkStatusActionResponse>>(
            new BulkChangeStatusCommand(tenantId, userId, parsedAction, body.CustomerIds, body.Reason),
            ct
        );

        if (result.IsSuccess)
            return Ok(result.Value);
        return StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    // ============== Portal + Fiscal profile ==============

    [HttpPost("{id:guid}/portal-invitations")]
    [HasPermission(CustomersPermissions.Manage)]
    [AllowActorTypes(ActorType.TenantAdmin, ActorType.PlatformAdmin)]
    [RateLimit("customer.g.write")]
    [ProducesResponseType<RequestPortalInvitationResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<Error>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<Error>(StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> RequestPortalInvitation(Guid id, CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out var userId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result<RequestPortalInvitationResponse>>(
            new RequestPortalInvitationCommand(tenantId, id, userId),
            ct
        );

        // 200 con el desenlace (Invited / Resent / AlreadyActive); un rechazo de Auth llega con su motivo.
        if (result.IsSuccess)
            return Ok(result.Value);
        if (result.Error.Code == "Customer.NotFound")
            return NotFound(result.Error);
        return StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    /// <summary>Segundo factor del portal del cliente (para la ficha): acceso al portal, activo y si la oficina lo exige.</summary>
    [HttpGet("{id:guid}/portal-mfa")]
    [HasPermission(CustomersPermissions.View)]
    [AllowActorTypes(ActorType.TenantEmployee, ActorType.TenantAdmin, ActorType.PlatformAdmin)]
    [RateLimit("customer.f.get")]
    [ProducesResponseType<PortalMfaStatus>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetPortalMfa(Guid id, CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out var userId))
            return Unauthorized();

        var canViewAll = await permissions.HasPermissionAsync(User, CustomersPermissions.ViewAll, ct);
        var result = await bus.InvokeAsync<Result<PortalMfaStatus>>(
            new GetCustomerPortalMfaQuery(tenantId, id, userId, canViewAll),
            ct
        );
        if (result.IsSuccess)
            return Ok(result.Value);
        if (result.Error.Code == "Customer.NotFound")
            return NotFound(result.Error);
        return StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    /// <summary>
    /// Quita el segundo factor del portal del cliente (perdió el teléfono o los códigos), tras verificar su
    /// identidad fuera del sistema. Si la oficina lo exige, el próximo login le pide activarlo de nuevo.
    /// Permiso propio solo admin (D-10), step-up y motivo obligatorio (D-16); cierra las sesiones del portal.
    /// </summary>
    [HttpPost("{id:guid}/portal-mfa/reset")]
    [HasPermission(CustomersPermissions.PortalMfaReset)]
    [AllowActorTypes(ActorType.TenantAdmin)]
    [RequireRecentAuthentication]
    [RateLimit("customer.g.write")]
    [ProducesResponseType<PortalMfaResetOutcome>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<Error>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<Error>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> ResetPortalMfa(
        Guid id,
        [FromBody] PortalCredentialAdministrationRequest request,
        CancellationToken ct
    )
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out var userId) || !TryGetReauthenticatedAt(out var reauthAt))
            return Unauthorized();

        var canViewAll = await permissions.HasPermissionAsync(User, CustomersPermissions.ViewAll, ct);
        var result = await bus.InvokeAsync<Result<PortalMfaResetOutcome>>(
            new ResetCustomerPortalMfaCommand(
                tenantId,
                id,
                userId,
                canViewAll,
                reauthAt,
                HttpContext.Connection.RemoteIpAddress?.ToString(),
                Request.Headers.UserAgent.ToString(),
                request.ReasonCode,
                request.ReasonNote,
                request.IdentityConfirmed
            ),
            ct
        );
        if (result.IsSuccess)
            return Ok(result.Value);
        if (result.Error.Code == "Customer.NotFound")
            return NotFound(result.Error);
        return StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    /// <summary>
    /// Credencial del portal del cliente para el panel "Sign-in security": estado y último link de reset (03 §14.2).
    /// Sin token, link ni correo. Auth decide qué acciones permite (hoy solo el Owner).
    /// </summary>
    [HttpGet("{id:guid}/portal-credentials")]
    [HasPermission(CustomersPermissions.PortalCredentialsSendReset)]
    [AllowActorTypes(ActorType.TenantAdmin)]
    [RateLimit("customer.f.get")]
    [ProducesResponseType<PortalCredentialStatusResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetPortalCredentials(Guid id, CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out var userId))
            return Unauthorized();

        var canViewAll = await permissions.HasPermissionAsync(User, CustomersPermissions.ViewAll, ct);
        var result = await bus.InvokeAsync<Result<PortalCredentialStatusResponse>>(
            new GetCustomerPortalCredentialsQuery(tenantId, id, userId, canViewAll),
            ct
        );
        if (result.IsSuccess)
            return Ok(result.Value);
        if (result.Error.Code == "Customer.NotFound")
            return NotFound(result.Error);
        return StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    /// <summary>
    /// Envía (o reenvía) el link de reset del portal al correo del cliente. La contraseña actual sigue sirviendo
    /// hasta que la cambie. Exige reautenticación reciente; Auth la vuelve a validar con el sobre M2M.
    /// </summary>
    [HttpPost("{id:guid}/portal-credentials/reset-link")]
    [HasPermission(CustomersPermissions.PortalCredentialsSendReset)]
    [AllowActorTypes(ActorType.TenantAdmin)]
    [RequireRecentAuthentication]
    [RateLimit("customer.n.portal_credential_admin")]
    [ProducesResponseType<ResetLinkIssuedResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<Error>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> SendPortalResetLink(Guid id, CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out var userId) || !TryGetReauthenticatedAt(out var reauthAt))
            return Unauthorized();

        var canViewAll = await permissions.HasPermissionAsync(User, CustomersPermissions.ViewAll, ct);
        var result = await bus.InvokeAsync<Result<ResetLinkIssuedResponse>>(
            new SendCustomerPortalResetLinkCommand(
                tenantId,
                id,
                userId,
                canViewAll,
                reauthAt,
                HttpContext.Connection.RemoteIpAddress?.ToString(),
                Request.Headers.UserAgent.ToString()
            ),
            ct
        );
        if (result.IsSuccess)
            return Ok(result.Value);
        if (result.Error.Code == "Customer.NotFound")
            return NotFound(result.Error);
        return StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    /// <summary>Cancela el link de reset pendiente del portal. No se avisa al cliente (Q-04).</summary>
    [HttpDelete("{id:guid}/portal-credentials/reset-link")]
    [HasPermission(CustomersPermissions.PortalCredentialsSendReset)]
    [AllowActorTypes(ActorType.TenantAdmin)]
    [RequireRecentAuthentication]
    [RateLimit("customer.n.portal_credential_admin")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<Error>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<Error>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> CancelPortalResetLink(Guid id, CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out var userId) || !TryGetReauthenticatedAt(out var reauthAt))
            return Unauthorized();

        var canViewAll = await permissions.HasPermissionAsync(User, CustomersPermissions.ViewAll, ct);
        var result = await bus.InvokeAsync<Result>(
            new CancelCustomerPortalResetLinkCommand(
                tenantId,
                id,
                userId,
                canViewAll,
                reauthAt,
                HttpContext.Connection.RemoteIpAddress?.ToString(),
                Request.Headers.UserAgent.ToString()
            ),
            ct
        );
        if (result.IsSuccess)
            return NoContent();
        if (result.Error.Code == "Customer.NotFound")
            return NotFound(result.Error);
        return StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    /// <summary>
    /// Pide que el cliente cambie la contraseña del portal en su próximo inicio de sesión (03 §14.2). Motivo
    /// obligatorio; la nota queda con la cuenta, no en la auditoría. Repetido: 200 con <c>alreadyInState</c>.
    /// </summary>
    [HttpPost("{id:guid}/portal-credentials/require-change")]
    [HasPermission(CustomersPermissions.PortalCredentialsRequireChange)]
    [AllowActorTypes(ActorType.TenantAdmin)]
    [RequireRecentAuthentication]
    [RateLimit("customer.n.portal_credential_admin")]
    [ProducesResponseType<CredentialStateChangedResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<Error>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<Error>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> RequirePortalPasswordChange(
        Guid id,
        [FromBody] PortalCredentialAdministrationRequest request,
        CancellationToken ct
    )
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out var userId) || !TryGetReauthenticatedAt(out var reauthAt))
            return Unauthorized();

        var canViewAll = await permissions.HasPermissionAsync(User, CustomersPermissions.ViewAll, ct);
        var result = await bus.InvokeAsync<Result<CredentialStateChangedResponse>>(
            new RequireCustomerPortalPasswordChangeCommand(
                tenantId,
                id,
                userId,
                canViewAll,
                reauthAt,
                HttpContext.Connection.RemoteIpAddress?.ToString(),
                Request.Headers.UserAgent.ToString(),
                request.ReasonCode,
                request.ReasonNote,
                request.IdentityConfirmed
            ),
            ct
        );
        if (result.IsSuccess)
            return Ok(result.Value);
        if (result.Error.Code == "Customer.NotFound")
            return NotFound(result.Error);
        return StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    /// <summary>
    /// Asegura la cuenta del portal: la contraseña deja de servir, se cierran sus sesiones y se envía un link seguro
    /// (03 §14.2). De nuevo sobre una cuenta asegurada = reenviar el link seguro (AJ-15).
    /// </summary>
    [HttpPost("{id:guid}/portal-credentials/secure")]
    [HasPermission(CustomersPermissions.PortalCredentialsSecure)]
    [AllowActorTypes(ActorType.TenantAdmin)]
    [RequireRecentAuthentication]
    [RateLimit("customer.n.portal_credential_admin")]
    [ProducesResponseType<AccountSecuredResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<Error>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<Error>(StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> SecurePortalAccount(
        Guid id,
        [FromBody] PortalCredentialAdministrationRequest request,
        CancellationToken ct
    )
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out var userId) || !TryGetReauthenticatedAt(out var reauthAt))
            return Unauthorized();

        var canViewAll = await permissions.HasPermissionAsync(User, CustomersPermissions.ViewAll, ct);
        var result = await bus.InvokeAsync<Result<AccountSecuredResponse>>(
            new SecureCustomerPortalAccountCommand(
                tenantId,
                id,
                userId,
                canViewAll,
                reauthAt,
                HttpContext.Connection.RemoteIpAddress?.ToString(),
                Request.Headers.UserAgent.ToString(),
                request.ReasonCode,
                request.ReasonNote,
                request.IdentityConfirmed
            ),
            ct
        );
        if (result.IsSuccess)
            return Ok(result.Value);
        if (result.Error.Code == "Customer.NotFound")
            return NotFound(result.Error);
        return StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    // El filtro de step-up ya exigió la marca; se reenvía a Auth en el sobre M2M.
    private bool TryGetReauthenticatedAt(out DateTime reauthenticatedAtUtc)
    {
        var found = User.TryGetReauthenticatedAt(out var reauthenticatedAt);
        reauthenticatedAtUtc = reauthenticatedAt.UtcDateTime;
        return found;
    }

    /// <summary>
    /// Sesiones de la cuenta del portal del cliente (historial por fecha de inicio). La ubicación aproximada
    /// solo con <c>customers.portal_sessions.location.view</c>.
    /// </summary>
    [HttpGet("{id:guid}/portal-sessions")]
    [HasPermission(CustomersPermissions.View)]
    [AllowActorTypes(ActorType.TenantEmployee, ActorType.TenantAdmin, ActorType.PlatformAdmin)]
    [RateLimit("customer.f.get")]
    [ProducesResponseType<PortalSessionPage>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetPortalSessions(
        Guid id,
        [FromQuery] DateTime? from,
        [FromQuery] DateTime? to,
        [FromQuery] int? page,
        [FromQuery] int? pageSize,
        CancellationToken ct
    )
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out var userId))
            return Unauthorized();

        Response.Headers.CacheControl = "no-store";
        var canViewAll = await permissions.HasPermissionAsync(User, CustomersPermissions.ViewAll, ct);
        var canSeeLocation = await permissions.HasPermissionAsync(
            User,
            CustomersPermissions.PortalSessionsLocationView,
            ct
        );
        var result = await bus.InvokeAsync<Result<PortalSessionPage>>(
            new GetCustomerPortalSessionsQuery(
                tenantId,
                id,
                userId,
                canViewAll,
                canSeeLocation,
                from,
                to,
                page,
                pageSize
            ),
            ct
        );
        if (result.IsSuccess)
            return Ok(result.Value);
        if (result.Error.Code == "Customer.NotFound")
            return NotFound(result.Error);
        return StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    /// <summary>Cierra una sesión del portal del cliente; el cliente sale en tiempo real.</summary>
    [HttpDelete("{id:guid}/portal-sessions/{sessionId:guid}")]
    [HasPermission(CustomersPermissions.Manage)]
    [AllowActorTypes(ActorType.TenantEmployee, ActorType.TenantAdmin, ActorType.PlatformAdmin)]
    [RateLimit("customer.g.write")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<Error>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> RevokePortalSession(Guid id, Guid sessionId, CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out var userId))
            return Unauthorized();

        var canViewAll = await permissions.HasPermissionAsync(User, CustomersPermissions.ViewAll, ct);
        var result = await bus.InvokeAsync<Result>(
            new RevokeCustomerPortalSessionCommand(tenantId, id, sessionId, userId, canViewAll),
            ct
        );
        if (result.IsSuccess)
            return NoContent();
        if (result.Error.Code == "Customer.NotFound")
            return NotFound(result.Error);
        return StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    /// <summary>Cierra todas las sesiones del portal del cliente; opcionalmente olvida sus dispositivos de confianza.</summary>
    [HttpDelete("{id:guid}/portal-sessions")]
    [HasPermission(CustomersPermissions.Manage)]
    [AllowActorTypes(ActorType.TenantEmployee, ActorType.TenantAdmin, ActorType.PlatformAdmin)]
    [RateLimit("customer.g.write")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<Error>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> RevokePortalSessions(
        Guid id,
        [FromQuery] bool forgetTrustedDevices,
        CancellationToken ct
    )
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out var userId))
            return Unauthorized();

        var canViewAll = await permissions.HasPermissionAsync(User, CustomersPermissions.ViewAll, ct);
        var result = await bus.InvokeAsync<Result>(
            new RevokeCustomerPortalSessionsCommand(tenantId, id, userId, canViewAll, forgetTrustedDevices),
            ct
        );
        if (result.IsSuccess)
            return NoContent();
        if (result.Error.Code == "Customer.NotFound")
            return NotFound(result.Error);
        return StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    [HttpPut("{id:guid}/fiscal-profile")]
    [HasPermission(CustomersPermissions.Manage)]
    // SP-17: el SSN y el banco los escribe la oficina; el operador solo guía.
    [AllowActorTypes(ActorType.TenantAdmin)]
    [DenyPlatformAdmin]
    [RateLimit("customer.g.write")]
    [ProducesResponseType<CustomerFiscalProfileResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> SetFiscalProfile(
        Guid id,
        [FromBody] SetCustomerFiscalProfileRequest body,
        CancellationToken ct
    )
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out var userId))
            return Unauthorized();

        var cmd = new SetCustomerFiscalProfileCommand(
            tenantId,
            id,
            userId,
            body.SubjectKind,
            body.TaxIdentifier,
            body.FilingStatus,
            body.PriorYearAgi,
            body.IsReturningCustomer,
            body.RefundBankAccount,
            body.RefundBankRouting
        );

        var result = await bus.InvokeAsync<Result<CustomerFiscalProfileResponse>>(cmd, ct);
        if (result.IsSuccess)
            return Ok(result.Value);
        if (result.Error.Code == "Customer.NotFound")
            return NotFound(result.Error);
        return StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    // Revela el SSN/ITIN/EIN en claro. Gateado por permiso granular (no solo el rol
    // TenantAdmin — un TenantEmployee puede recibir este permiso puntual sin volverse
    // admin), con audit trail (quien/cuando/IP) y rate limit propio para desanimar
    // scraping aunque el actor tenga el permiso.
    [HttpGet("{id:guid}/fiscal-profile/tax-identifier")]
    [HasPermission(CustomersPermissions.FiscalProfileReveal)]
    // DV2-18: solo la oficina; el operador no revela aunque el «pasa todo» siga activo.
    [AllowActorTypes(ActorType.TenantEmployee, ActorType.TenantAdmin)]
    [DenyPlatformAdmin]
    [RateLimit("customer.n.fiscal_reveal")]
    [ProducesResponseType<RevealedTaxIdentifierResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> RevealTaxIdentifier(Guid id, CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out var userId))
            return Unauthorized();

        var canViewAll = await permissions.HasPermissionAsync(User, CustomersPermissions.ViewAll, ct);

        var cmd = new RevealTaxIdentifierCommand(
            tenantId,
            id,
            userId,
            HttpContext.TraceIdentifier,
            HttpContext.Connection.RemoteIpAddress?.ToString(),
            Request.Headers.UserAgent.ToString(),
            canViewAll
        );

        var result = await bus.InvokeAsync<Result<RevealedTaxIdentifierResponse>>(cmd, ct);
        if (result.IsSuccess)
            return Ok(result.Value);
        if (result.Error.Code is "Customer.NotFound" or "FiscalProfile.NotFound")
            return NotFound(result.Error);
        return StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    // DV2-23b: CSV del directorio de la oficina del token, con el identificador fiscal solo enmascarado y auditado.
    // Solo el TenantAdmin; el operador nunca (DV2-05).
    [HttpPost("export")]
    [ClosedTenantExportRoute]
    [HasPermission(CustomersPermissions.DirectoryExport)]
    [AllowActorTypes(ActorType.TenantAdmin)]
    [DenyPlatformAdmin]
    [RateLimit("customer.n.directory_export")]
    [Produces("text/csv")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> ExportDirectory(
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] ExportCustomerDirectoryRequest? body,
        CancellationToken ct
    )
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out var userId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result<CustomerDirectoryExport>>(
            new ExportCustomerDirectoryQuery(
                tenantId,
                userId,
                body?.Status ?? CustomerStatusFilter.All,
                HttpContext.Connection.RemoteIpAddress?.ToString(),
                Request.Headers.UserAgent.ToString(),
                HttpContext.TraceIdentifier
            ),
            ct
        );
        if (result.IsFailure)
            return StatusCode(result.Error.ToHttpStatusCode(), result.Error);

        Response.Headers.CacheControl = "no-store";
        var export = result.Value;
        return File(CsvWriter.WriteWithBom(export.Headers, export.Rows), "text/csv", export.FileName);
    }

    // CP-08 (D-45): el directorio con el identificador fiscal completo, en un ZIP cifrado. Devuelve el enlace de 24
    // horas y la contraseña (una sola vez). Solo el TenantAdmin recién reautenticado; el operador nunca.
    [HttpPost("export/full-tax-ids")]
    [ClosedTenantExportRoute]
    [HasPermission(CustomersPermissions.DirectoryExport)]
    [AllowActorTypes(ActorType.TenantAdmin)]
    [DenyPlatformAdmin]
    [RequireRecentAuthentication]
    [RateLimit("customer.n.directory_export")]
    [ProducesResponseType<FullTaxIdExportResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> ExportFullTaxIds(CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out var userId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result<FullTaxIdExportResponse>>(
            new ExportFullTaxIdsCommand(
                tenantId,
                userId,
                HttpContext.Connection.RemoteIpAddress?.ToString(),
                Request.Headers.UserAgent.ToString(),
                HttpContext.TraceIdentifier
            ),
            ct
        );
        if (result.IsFailure)
            return StatusCode(result.Error.ToHttpStatusCode(), result.Error);

        Response.Headers.CacheControl = "no-store";
        return Ok(result.Value);
    }

    [HttpPut("{id:guid}/relations/{relationId:guid}/fiscal-profile")]
    [HasPermission(CustomersPermissions.Manage)]
    // SP-17: el SSN y el banco los escribe la oficina; el operador solo guía.
    [AllowActorTypes(ActorType.TenantAdmin)]
    [DenyPlatformAdmin]
    [RateLimit("customer.g.write")]
    [ProducesResponseType<RelationFiscalProfileResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> SetRelationFiscalProfile(
        Guid id,
        Guid relationId,
        [FromBody] SetRelationFiscalProfileRequest body,
        CancellationToken ct
    )
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out var userId))
            return Unauthorized();

        var cmd = new SetRelationFiscalProfileCommand(
            tenantId,
            id,
            relationId,
            userId,
            body.Role,
            body.TaxIdentifier,
            body.TaxYear,
            body.QualifiesAsDependent,
            body.LivedWithTaxpayer
        );

        var result = await bus.InvokeAsync<Result<RelationFiscalProfileResponse>>(cmd, ct);
        if (result.IsSuccess)
            return Ok(result.Value);
        if (result.Error.Code is "Customer.NotFound" or "Relation.NotFound")
            return NotFound(result.Error);
        return StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }
}
