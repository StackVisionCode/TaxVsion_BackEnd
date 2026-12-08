using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Authorization;
using BuildingBlocks.Results;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.Identity;
using BuildingBlocks.Web.RateLimiting;
using BuildingBlocks.Web.ResourceAuthorization;
using BuildingBlocks.Web.Results;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using TaxVision.Signature.Api.Requests;
using TaxVision.Signature.Application.Abstractions;
using TaxVision.Signature.Application.Audit;
using TaxVision.Signature.Application.Delivery;
using TaxVision.Signature.Application.Quota;
using TaxVision.Signature.Application.Requests;
using TaxVision.Signature.Application.Requests.Commands.AddDocument;
using TaxVision.Signature.Application.Requests.Commands.AddSigner;
using TaxVision.Signature.Application.Requests.Commands.Cancel;
using TaxVision.Signature.Application.Requests.Commands.CancelSchedule;
using TaxVision.Signature.Application.Requests.Commands.ChangePreparer;
using TaxVision.Signature.Application.Requests.Commands.ClearPractitionerPin;
using TaxVision.Signature.Application.Requests.Commands.ClearPreparer;
using TaxVision.Signature.Application.Requests.Commands.Create;
using TaxVision.Signature.Application.Requests.Commands.Delete;
using TaxVision.Signature.Application.Requests.Commands.ExtendExpiration;
using TaxVision.Signature.Application.Requests.Commands.LegalHold;
using TaxVision.Signature.Application.Requests.Commands.PlaceField;
using TaxVision.Signature.Application.Requests.Commands.PreparerFields;
using TaxVision.Signature.Application.Requests.Commands.RemoveDocument;
using TaxVision.Signature.Application.Requests.Commands.RemoveField;
using TaxVision.Signature.Application.Requests.Commands.RemoveSigner;
using TaxVision.Signature.Application.Requests.Commands.ReorderDocuments;
using TaxVision.Signature.Application.Requests.Commands.ReorderSigners;
using TaxVision.Signature.Application.Requests.Commands.ReplaceDocumentFile;
using TaxVision.Signature.Application.Requests.Commands.ResendSignerInvitation;
using TaxVision.Signature.Application.Requests.Commands.RetrySealing;
using TaxVision.Signature.Application.Requests.Commands.ScheduleSend;
using TaxVision.Signature.Application.Requests.Commands.Send;
using TaxVision.Signature.Application.Requests.Commands.SetPractitionerPin;
using TaxVision.Signature.Application.Requests.Commands.SetPreparer;
using TaxVision.Signature.Application.Requests.Commands.SignAsPreparer;
using TaxVision.Signature.Application.Requests.Commands.Update;
using TaxVision.Signature.Application.Requests.Commands.UpsertDraft;
using TaxVision.Signature.Application.Requests.Queries.GetById;
using TaxVision.Signature.Application.Requests.Queries.List;
using TaxVision.Signature.Application.Requests.Queries.PreparerCandidates;
using TaxVision.Signature.Application.Requests.Queries.Summary;
using TaxVision.Signature.Domain.Requests;
using TaxVision.Signature.Domain.Requests.ValueObjects;
using Wolverine;

namespace TaxVision.Signature.Api.Controllers;

/// <summary>
/// Endpoints staff del ciclo de vida de solicitudes de firma. Todos los TenantId
/// vienen del JWT — nunca del cuerpo/query. Autorización por permisos granulares.
/// </summary>
[ApiController]
[Route("signature/requests")]
[Authorize]
[AllowActorTypes(ActorType.TenantEmployee, ActorType.TenantAdmin, ActorType.PlatformAdmin)]
public sealed class SignatureRequestsController(
    IMessageBus bus,
    ISignatureRequestRepository signatureRequests,
    IAuthorizationService authorizationService,
    IUserPermissionsSource permissionsSource,
    IOptionsMonitor<ResourceOwnershipOptions> ownershipOptions
) : ControllerBase
{
    /// <summary>
    /// RBAC Fase 4 (RBAC_Hardening_Plan.md) — chequeo de ownership tras flag, compartido por
    /// Send/Cancel/ExtendExpiration. Mismo criterio que ShareLinksController.CheckOwnershipAsync:
    /// si el flag está apagado (default) o la solicitud ya no existe, no bloquea nada acá — el 404
    /// real lo sigue devolviendo el handler de siempre.
    /// </summary>
    private async Task<IActionResult?> CheckOwnershipAsync(
        Guid tenantId,
        Guid signatureRequestId,
        Microsoft.AspNetCore.Authorization.Infrastructure.OperationAuthorizationRequirement operation,
        CancellationToken ct
    )
    {
        if (!ownershipOptions.CurrentValue.Enabled)
            return null;

        var existing = await signatureRequests.GetByIdAsync(tenantId, signatureRequestId, ct);
        if (existing is null)
            return null;

        var authorized = await authorizationService.AuthorizeAsync(User, existing, operation);
        return authorized.Succeeded
            ? null
            : StatusCode(
                StatusCodes.Status403Forbidden,
                new Error(
                    "SignatureRequest.NotOwner",
                    "Only the request's creator or a user with signature-request-management permission can perform this action."
                )
            );
    }

    // ---------- POST /signature/requests ----------
    [HttpPost]
    [HasPermission(SignaturePermissions.RequestCreate)]
    [RateLimit("signature.g.request_create")]
    [ProducesResponseType<SignatureRequestResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Create([FromBody] CreateSignatureRequestBody body, CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out var userId))
            return Unauthorized();

        // P2/P8: los toggles de entrega solo los controla quien tiene signature.document.send. Un
        // empleado sin el permiso (o con deny per-usuario) no puede activarlos: se fuerzan a false,
        // materializando "el preparador controla lo que envía el empleado". Los admins del tenant
        // (Tenant/Platform) siempre pueden — igual que el bypass de [HasPermission] — para no depender
        // de que la proyección de permisos ya tenga sembrado el permiso nuevo.
        var isAdmin = User.GetActorType() is ActorType.TenantAdmin or ActorType.PlatformAdmin;
        var canDeliver =
            isAdmin || await permissionsSource.HasPermissionAsync(User, SignaturePermissions.DocumentSend, ct);
        // Sin permiso de delivery: fuerza false (no ignores el default del tenant que podría permitirlo).
        bool? sendSealed = canDeliver ? body.SendSealedDocumentToSigners : false;
        // Igual que sendSealed: con permiso, null pasa al handler para que resuelva el default del tenant;
        // sin permiso se fuerza false (el preparador controla lo que envía el empleado).
        bool? sendCertificate = canDeliver ? body.SendCertificateToSigners : false;
        // Política legal del despacho (certificado + consentimiento ESIGN): solo un admin puede override
        // por request. Un no-admin siempre hereda el default del tenant — forzamos null para que el
        // handler lo resuelva. Defensa en profundidad: el front además oculta estos toggles (B5).
        bool? generateCertificate = isAdmin ? body.GenerateCertificate : null;
        bool? requiresConsent = isAdmin ? body.RequiresConsent : null;

        var audienceResult = MapAudience(body.PartialCopyAudience);
        if (audienceResult.IsFailure)
            return BadRequest(new { error = audienceResult.Error.Code, message = audienceResult.Error.Message });
        var footerModes = FooterModeInput.ParseEach(body.Documents.Select(document => document.FooterMode));
        if (footerModes.IsFailure)
            return BadRequest(footerModes.Error);

        var cmd = new CreateSignatureRequestCommand(
            tenantId,
            userId,
            body.Title,
            body.Description,
            body.Category,
            body.Documents.Select(
                    (document, index) =>
                        new CreateSignatureRequestDocumentDto(
                            document.OriginalFileId,
                            document.Title,
                            document.Note,
                            footerModes.Value[index]
                        )
                )
                .ToList(),
            body.TokenExpirationHours,
            body.RequiresSequentialSigning,
            requiresConsent,
            generateCertificate,
            sendSealed,
            sendCertificate,
            body.AutoRemindersEnabled,
            body.ReminderIntervalHours,
            body.SendPartialCopyOnEachSignature,
            audienceResult.Value,
            body.ExpirationEnabled,
            body.CertificateGenerationMode
        );

        var result = await bus.InvokeAsync<Result<SignatureRequestResponse>>(cmd, ct);
        return result.IsSuccess
            ? Created($"/signature/requests/{result.Value.Id}", result.Value)
            : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    // ---------- GET /signature/requests ----------
    [HttpGet]
    [HasPermission(SignaturePermissions.RequestRead)]
    [RateLimit("signature.f.request_read")]
    [ProducesResponseType<ListSignatureRequestsResult>(StatusCodes.Status200OK)]
    public async Task<ActionResult<ListSignatureRequestsResult>> List(
        [FromQuery] SignatureRequestStatus? status = null,
        [FromQuery] string? category = null,
        [FromQuery] int page = 1,
        [FromQuery] int size = 20,
        [FromQuery] bool editableOnly = false,
        [FromQuery] Guid? customerId = null,
        [FromQuery] bool expiring = false,
        [FromQuery] string? assignee = null,
        CancellationToken ct = default
    )
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out var userId))
            return Unauthorized();

        // Bypass admin: customers.view_all (PlatformAdmin/TenantAdmin/supervisor) ve todas las solicitudes.
        var canViewAll = await permissionsSource.HasPermissionAsync(User, CustomersPermissions.ViewAll, ct);
        // Filtros del dashboard; un assignee distinto de "me" se ignora.
        var mineOnly = string.Equals(assignee, "me", StringComparison.OrdinalIgnoreCase);
        var result = await bus.InvokeAsync<ListSignatureRequestsResult>(
            new ListSignatureRequestsQuery(
                tenantId,
                status,
                category,
                page,
                size,
                userId,
                canViewAll,
                editableOnly,
                customerId,
                expiring,
                mineOnly,
                DateTime.UtcNow
            ),
            ct
        );
        return Ok(result);
    }

    // ---------- GET /signature/requests/summary ----------
    // Resumen del widget de firmas con el mismo recorte que la lista; días de la oficina, ambos inclusive.
    // scope: vacío = como siempre; me = lo que creó quien llama; office = toda la oficina (users.work.view).
    [HttpGet("summary")]
    [HasPermission(SignaturePermissions.RequestRead)]
    [RateLimit("signature.f.request_read")]
    [ProducesResponseType<SignatureRequestsSummaryResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<Error>(StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> Summary(
        [FromQuery] DateOnly? from = null,
        [FromQuery] DateOnly? to = null,
        [FromQuery] string? scope = null,
        CancellationToken ct = default
    )
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out var userId))
            return Unauthorized();
        if (!DashboardScopes.TryParse(scope, out var parsed))
            return BadRequest(SignatureRequestsSummaryErrors.ScopeInvalid);

        var canViewAll = await permissionsSource.HasPermissionAsync(User, CustomersPermissions.ViewAll, ct);
        // El permiso de oficina sale del token; el handler decide con él.
        var canViewOffice =
            parsed == DashboardScope.Office
            && await permissionsSource.HasPermissionAsync(User, UserManagementPermissions.UsersWorkView, ct);
        var result = await bus.InvokeAsync<Result<SignatureRequestsSummaryResponse>>(
            new GetSignatureRequestsSummaryQuery(
                tenantId,
                userId,
                canViewAll,
                from,
                to,
                DateTime.UtcNow,
                parsed,
                canViewOffice
            ),
            ct
        );
        if (result.IsSuccess)
            return Ok(result.Value);
        var status =
            result.Error == SignatureRequestsSummaryErrors.OfficeForbidden
                ? StatusCodes.Status403Forbidden
                : result.Error.ToHttpStatusCode();
        return StatusCode(status, result.Error);
    }

    // ---------- GET /signature/requests/{id} ----------
    [HttpGet("{id:guid}")]
    [HasPermission(SignaturePermissions.RequestRead)]
    [RateLimit("signature.f.request_read")]
    [ProducesResponseType<SignatureRequestResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetById([FromRoute] Guid id, CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out var userId))
            return Unauthorized();

        var canViewAll = await permissionsSource.HasPermissionAsync(User, CustomersPermissions.ViewAll, ct);
        var result = await bus.InvokeAsync<SignatureRequestResponse?>(
            new GetSignatureRequestByIdQuery(tenantId, id, userId, canViewAll),
            ct
        );
        return result is null ? NotFound() : Ok(result);
    }

    // ---------- GET /signature/requests/{id}/audit ----------
    // F7 — timeline del audit chain. Lectura rica (payload desencapsulado) para el preparador.
    [HttpGet("{id:guid}/audit")]
    [HasPermission(SignaturePermissions.DocumentAuditRead)]
    [RateLimit("signature.f.request_read")]
    [ProducesResponseType<AuditTrailResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetAuditTrail([FromRoute] Guid id, CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out _))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result<AuditTrailResponse>>(new GetAuditTrailQuery(tenantId, id), ct);
        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    // ---------- POST /signature/requests/{id}/signers ----------
    [HttpPost("{id:guid}/signers")]
    [HasPermission(SignaturePermissions.RequestCreate)]
    [RateLimit("signature.g.request_manage")]
    [ProducesResponseType<SignerResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> AddSigner([FromRoute] Guid id, [FromBody] AddSignerBody body, CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out _))
            return Unauthorized();

        var forbidden = await CheckOwnershipAsync(tenantId, id, Operations.Update, ct);
        if (forbidden is not null)
            return forbidden;

        var cmd = new AddSignerCommand(
            tenantId,
            id,
            body.Email,
            body.FullName,
            PhoneNumber: body.PhoneNumber,
            Language: body.Language,
            VerificationMethod: body.VerificationMethod
        );
        var result = await bus.InvokeAsync<Result<SignerResponse>>(cmd, ct);
        return result.IsSuccess
            ? Created($"/signature/requests/{id}/signers/{result.Value.Id}", result.Value)
            : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    // ---------- DELETE /signature/requests/{id}/signers/{signerId} ----------
    [HttpDelete("{id:guid}/signers/{signerId:guid}")]
    [HasPermission(SignaturePermissions.RequestCreate)]
    [RateLimit("signature.g.request_manage")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> RemoveSigner([FromRoute] Guid id, [FromRoute] Guid signerId, CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out _))
            return Unauthorized();

        var forbidden = await CheckOwnershipAsync(tenantId, id, Operations.Update, ct);
        if (forbidden is not null)
            return forbidden;

        var result = await bus.InvokeAsync<Result>(new RemoveSignerCommand(tenantId, id, signerId), ct);
        return result.IsSuccess ? NoContent() : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    // ---------- PUT /signature/requests/{id}/signers/order ----------
    [HttpPut("{id:guid}/signers/order")]
    [HasPermission(SignaturePermissions.RequestCreate)]
    [RateLimit("signature.g.request_manage")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> ReorderSigners(
        [FromRoute] Guid id,
        [FromBody] ReorderSignersBody body,
        CancellationToken ct
    )
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out _))
            return Unauthorized();

        var forbidden = await CheckOwnershipAsync(tenantId, id, Operations.Update, ct);
        if (forbidden is not null)
            return forbidden;

        var result = await bus.InvokeAsync<Result>(new ReorderSignersCommand(tenantId, id, body.OrderedSignerIds), ct);
        return result.IsSuccess ? NoContent() : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    // ---------- POST /signature/requests/{id}/documents ----------
    [HttpPost("{id:guid}/documents")]
    [HasPermission(SignaturePermissions.RequestCreate)]
    [RateLimit("signature.g.request_manage")]
    [ProducesResponseType<SignatureRequestDocumentResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<Error>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> AddDocument(
        [FromRoute] Guid id,
        [FromBody] AddRequestDocumentBody body,
        CancellationToken ct
    )
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out _))
            return Unauthorized();

        var forbidden = await CheckOwnershipAsync(tenantId, id, Operations.Update, ct);
        if (forbidden is not null)
            return forbidden;

        var footerMode = FooterModeInput.Parse(body.FooterMode, FooterModeInput.DocumentInvalid);
        if (footerMode.IsFailure)
            return BadRequest(footerMode.Error);

        var result = await bus.InvokeAsync<Result<SignatureRequestDocumentResponse>>(
            new AddDocumentCommand(
                tenantId,
                id,
                body.OriginalFileId,
                body.Title,
                body.Note,
                body.PageCount,
                footerMode.Value
            ),
            ct
        );
        return result.IsSuccess
            ? Created($"/signature/requests/{id}/documents/{result.Value.Id}", result.Value)
            : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    // ---------- PUT /signature/requests/{id}/documents/{documentId}/original ----------
    // F9 — Reemplaza el PDF original de un documento del borrador. Si cambia el número de páginas,
    // el aggregate invalida los campos y la respuesta reporta cuántos cayeron para que la UI avise.
    [HttpPut("{id:guid}/documents/{documentId:guid}/original")]
    [HasPermission(SignaturePermissions.RequestCreate)]
    [RateLimit("signature.g.request_manage")]
    [ProducesResponseType<ReplaceDocumentFileResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<Error>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> ReplaceDocumentFile(
        [FromRoute] Guid id,
        [FromRoute] Guid documentId,
        [FromBody] ReplaceRequestDocumentFileBody body,
        CancellationToken ct
    )
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out _))
            return Unauthorized();

        var forbidden = await CheckOwnershipAsync(tenantId, id, Operations.Update, ct);
        if (forbidden is not null)
            return forbidden;

        var result = await bus.InvokeAsync<Result<ReplaceDocumentFileResponse>>(
            new ReplaceDocumentFileCommand(tenantId, id, documentId, body.NewFileId, body.NewPageCount),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    // ---------- DELETE /signature/requests/{id}/documents/{documentId} ----------
    [HttpDelete("{id:guid}/documents/{documentId:guid}")]
    [HasPermission(SignaturePermissions.RequestCreate)]
    [RateLimit("signature.g.request_manage")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<Error>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> RemoveDocument(
        [FromRoute] Guid id,
        [FromRoute] Guid documentId,
        CancellationToken ct
    )
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out _))
            return Unauthorized();

        var forbidden = await CheckOwnershipAsync(tenantId, id, Operations.Update, ct);
        if (forbidden is not null)
            return forbidden;

        var result = await bus.InvokeAsync<Result>(new RemoveDocumentCommand(tenantId, id, documentId), ct);
        return result.IsSuccess ? NoContent() : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    // ---------- PUT /signature/requests/{id}/documents/order ----------
    [HttpPut("{id:guid}/documents/order")]
    [HasPermission(SignaturePermissions.RequestCreate)]
    [RateLimit("signature.g.request_manage")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<Error>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> ReorderDocuments(
        [FromRoute] Guid id,
        [FromBody] ReorderDocumentsBody body,
        CancellationToken ct
    )
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out _))
            return Unauthorized();

        var forbidden = await CheckOwnershipAsync(tenantId, id, Operations.Update, ct);
        if (forbidden is not null)
            return forbidden;

        var result = await bus.InvokeAsync<Result>(
            new ReorderDocumentsCommand(tenantId, id, body.OrderedDocumentIds),
            ct
        );
        return result.IsSuccess ? NoContent() : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    // ---------- POST /signature/requests/{id}/fields ----------
    [HttpPost("{id:guid}/fields")]
    [HasPermission(SignaturePermissions.DocumentPrepare)]
    [RateLimit("signature.g.request_manage")]
    [ProducesResponseType<SignatureFieldResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> PlaceField(
        [FromRoute] Guid id,
        [FromBody] PlaceFieldBody body,
        CancellationToken ct
    )
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out _))
            return Unauthorized();

        var forbidden = await CheckOwnershipAsync(tenantId, id, Operations.Update, ct);
        if (forbidden is not null)
            return forbidden;

        var cmd = new PlaceFieldCommand(
            tenantId,
            id,
            body.SignerId,
            body.DocumentId,
            body.Kind,
            body.Page,
            body.X,
            body.Y,
            body.Width,
            body.Height,
            body.Label,
            body.IsRequired,
            body.FontSizePt
        );
        var result = await bus.InvokeAsync<Result<SignatureFieldResponse>>(cmd, ct);
        return result.IsSuccess
            ? Created($"/signature/requests/{id}/fields/{result.Value.Id}", result.Value)
            : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    // ---------- DELETE /signature/requests/{id}/signers/{signerId}/fields/{fieldId} ----------
    [HttpDelete("{id:guid}/signers/{signerId:guid}/fields/{fieldId:guid}")]
    [HasPermission(SignaturePermissions.DocumentPrepare)]
    [RateLimit("signature.g.request_manage")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> RemoveField(
        [FromRoute] Guid id,
        [FromRoute] Guid signerId,
        [FromRoute] Guid fieldId,
        CancellationToken ct
    )
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out _))
            return Unauthorized();

        var forbidden = await CheckOwnershipAsync(tenantId, id, Operations.Update, ct);
        if (forbidden is not null)
            return forbidden;

        var result = await bus.InvokeAsync<Result>(new RemoveFieldCommand(tenantId, id, signerId, fieldId), ct);
        return result.IsSuccess ? NoContent() : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    // ---------- POST /signature/requests/{id}/preparer-fields ----------
    // Coloca un campo del preparador (canal paralelo, Form 8879). Se estampa con su firma al sellar.
    [HttpPost("{id:guid}/preparer-fields")]
    [HasPermission(SignaturePermissions.DocumentPrepare)]
    [RateLimit("signature.g.request_manage")]
    [ProducesResponseType<PreparerFieldResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> PlacePreparerField(
        [FromRoute] Guid id,
        [FromBody] PlacePreparerFieldBody body,
        CancellationToken ct
    )
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out _))
            return Unauthorized();

        var forbidden = await CheckOwnershipAsync(tenantId, id, Operations.Update, ct);
        if (forbidden is not null)
            return forbidden;

        var cmd = new PlacePreparerFieldCommand(
            tenantId,
            id,
            body.DocumentId,
            body.Kind,
            body.Page,
            body.X,
            body.Y,
            body.Width,
            body.Height,
            body.Label
        );
        var result = await bus.InvokeAsync<Result<PreparerFieldResponse>>(cmd, ct);
        return result.IsSuccess
            ? Created($"/signature/requests/{id}/preparer-fields/{result.Value.Id}", result.Value)
            : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    // ---------- DELETE /signature/requests/{id}/preparer-fields/{fieldId} ----------
    [HttpDelete("{id:guid}/preparer-fields/{fieldId:guid}")]
    [HasPermission(SignaturePermissions.DocumentPrepare)]
    [RateLimit("signature.g.request_manage")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> RemovePreparerField(
        [FromRoute] Guid id,
        [FromRoute] Guid fieldId,
        CancellationToken ct
    )
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out _))
            return Unauthorized();

        var forbidden = await CheckOwnershipAsync(tenantId, id, Operations.Update, ct);
        if (forbidden is not null)
            return forbidden;

        var result = await bus.InvokeAsync<Result>(new RemovePreparerFieldCommand(tenantId, id, fieldId), ct);
        return result.IsSuccess ? NoContent() : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    // ---------- PUT /signature/requests/{id}/preparer-signature ----------
    // Fija qué firma reutilizable se estampará por el preparador (o la efectiva si no se envía fileId).
    [HttpPut("{id:guid}/preparer-signature")]
    [HasPermission(SignaturePermissions.DocumentPrepare)]
    [RateLimit("signature.g.request_manage")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> SetPreparerSignature(
        [FromRoute] Guid id,
        [FromBody] SetPreparerSignatureBody body,
        CancellationToken ct
    )
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out var userId))
            return Unauthorized();

        var forbidden = await CheckOwnershipAsync(tenantId, id, Operations.Update, ct);
        if (forbidden is not null)
            return forbidden;

        var isAdmin = User.GetActorType() is ActorType.TenantAdmin or ActorType.PlatformAdmin;
        // F4: el claim "signature.sign_own" habilita firmar con la propia; sin él, el handler cae a la de oficina.
        var hasSignOwn = isAdmin || await permissionsSource.HasPermissionAsync(User, SignaturePermissions.SignOwn, ct);
        var result = await bus.InvokeAsync<Result>(
            new SetPreparerSignatureCommand(tenantId, id, userId, isAdmin, hasSignOwn, body.SignatureFileId),
            ct
        );
        return result.IsSuccess ? NoContent() : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    // ---------- POST /signature/requests/{id}/send ----------
    [HttpPost("{id:guid}/send")]
    [HasPermission(SignaturePermissions.RequestCreate)]
    [RateLimit("signature.g.request_send")]
    [ProducesResponseType(StatusCodes.Status202Accepted)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<Error>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Send([FromRoute] Guid id, CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out var userId))
            return Unauthorized();

        var forbidden = await CheckOwnershipAsync(tenantId, id, Operations.Send, ct);
        if (forbidden is not null)
            return forbidden;

        var result = await bus.InvokeAsync<Result>(new SendSignatureRequestCommand(tenantId, id, userId), ct);
        return result.IsSuccess ? Accepted() : StatusCode(SendStatusCode(result.Error), result.Error);
    }

    // ---------- POST /signature/requests/{id}/schedule ----------
    // F3: programa el envío a futuro. UTC. Mismo permiso + ownership que Send.
    [HttpPost("{id:guid}/schedule")]
    [HasPermission(SignaturePermissions.RequestCreate)]
    [RateLimit("signature.g.request_manage")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<Error>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Schedule(
        [FromRoute] Guid id,
        [FromBody] ScheduleSendBody body,
        CancellationToken ct
    )
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out _))
            return Unauthorized();

        var forbidden = await CheckOwnershipAsync(tenantId, id, Operations.Send, ct);
        if (forbidden is not null)
            return forbidden;

        var result = await bus.InvokeAsync<Result>(new ScheduleSendCommand(tenantId, id, body.ScheduledSendAtUtc), ct);
        return result.IsSuccess ? NoContent() : StatusCode(SendStatusCode(result.Error), result.Error);
    }

    // Sin solicitudes en el período: conflicto con el estado de la cuota (409), como los demás códigos de cuota.
    private static int SendStatusCode(Error error) =>
        error.Code == SignatureQuotaErrors.ExceededCode ? StatusCodes.Status409Conflict : error.ToHttpStatusCode();

    // ---------- DELETE /signature/requests/{id}/schedule ----------
    // F3: cancela la programación y vuelve a Draft. Mismo permiso + ownership que Schedule.
    [HttpDelete("{id:guid}/schedule")]
    [HasPermission(SignaturePermissions.RequestCreate)]
    [RateLimit("signature.g.request_manage")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<Error>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> CancelSchedule([FromRoute] Guid id, CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out _))
            return Unauthorized();

        var forbidden = await CheckOwnershipAsync(tenantId, id, Operations.Send, ct);
        if (forbidden is not null)
            return forbidden;

        var result = await bus.InvokeAsync<Result>(new CancelScheduleCommand(tenantId, id), ct);
        return result.IsSuccess ? NoContent() : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    // ---------- POST /signature/requests/{id}/sealing/retry ----------
    // Sellado fallido: la oficina lo vuelve a pedir. Mismo permiso + ownership que Send.
    [HttpPost("{id:guid}/sealing/retry")]
    [HasPermission(SignaturePermissions.RequestCreate)]
    [RateLimit("signature.g.request_manage")]
    [ProducesResponseType(StatusCodes.Status202Accepted)]
    [ProducesResponseType<Error>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> RetrySealing([FromRoute] Guid id, CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out _))
            return Unauthorized();

        var forbidden = await CheckOwnershipAsync(tenantId, id, Operations.Send, ct);
        if (forbidden is not null)
            return forbidden;

        var result = await bus.InvokeAsync<Result>(new RetrySealingCommand(tenantId, id), ct);
        return result.IsSuccess ? Accepted() : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    // ---------- POST /signature/requests/{id}/cancel ----------
    [HttpPost("{id:guid}/cancel")]
    [HasPermission(SignaturePermissions.RequestCancel)]
    [RateLimit("signature.g.request_manage")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Cancel(
        [FromRoute] Guid id,
        [FromBody] CancelSignatureRequestBody body,
        CancellationToken ct
    )
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out var userId))
            return Unauthorized();

        var forbidden = await CheckOwnershipAsync(tenantId, id, Operations.Cancel, ct);
        if (forbidden is not null)
            return forbidden;

        // CanceledByUserDisplayName=null: scaffolding del contrato Actor del notifications MD.
        // El JWT actual no emite claim `name` (ver JwtTokenGenerator en Auth: solo sub/email/
        // tenant_id/actor_type/perm_v/…). Agregar FirstName al dominio User + emitir el claim
        // es una fase propia; mientras no exista, el consumer de Communication seguirá
        // mostrando "Signature request canceled" sin el autor nominal — comportamiento idéntico
        // al previo a este scaffolding.
        var result = await bus.InvokeAsync<Result>(
            new CancelSignatureRequestCommand(tenantId, id, userId, CanceledByUserDisplayName: null, body.Reason),
            ct
        );
        return result.IsSuccess ? NoContent() : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    // ---------- PUT /signature/requests/{id} ----------
    // Edita la metadata de un borrador (Draft/Ready). El dominio rechaza editar una enviada/terminal.
    [HttpPut("{id:guid}")]
    [HasPermission(SignaturePermissions.RequestCreate)]
    [RateLimit("signature.g.request_manage")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Update(
        [FromRoute] Guid id,
        [FromBody] UpdateSignatureRequestBody body,
        CancellationToken ct
    )
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out _))
            return Unauthorized();

        var forbidden = await CheckOwnershipAsync(tenantId, id, Operations.Update, ct);
        if (forbidden is not null)
            return forbidden;

        var audienceResult = MapAudience(body.PartialCopyAudience);
        if (audienceResult.IsFailure)
            return BadRequest(new { error = audienceResult.Error.Code, message = audienceResult.Error.Message });

        var result = await bus.InvokeAsync<Result>(
            new UpdateSignatureRequestCommand(
                tenantId,
                id,
                body.Title,
                body.Description,
                body.Category,
                body.TokenExpirationHours,
                body.SendSealedDocumentToSigners,
                body.SendCertificateToSigners,
                body.AutoRemindersEnabled,
                body.ReminderIntervalHours,
                body.SendPartialCopyOnEachSignature,
                audienceResult.Value,
                body.ExpirationEnabled,
                body.CertificateGenerationMode
            ),
            ct
        );
        return result.IsSuccess ? NoContent() : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    // ---------- PUT /signature/requests/{id}/draft ----------
    // Autosave: reconcilia metadata + signers + fields en una sola transacción. Misma autoridad y
    // ownership que un Update de metadata. Devuelve el UpdatedAtUtc para el próximo autosave.
    [HttpPut("{id:guid}/draft")]
    [HasPermission(SignaturePermissions.RequestCreate)]
    [RateLimit("signature.g.request_manage")]
    [ProducesResponseType<UpsertSignatureDraftResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<Error>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> UpsertDraft(
        [FromRoute] Guid id,
        [FromBody] UpsertDraftBody body,
        CancellationToken ct
    )
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out _))
            return Unauthorized();

        var forbidden = await CheckOwnershipAsync(tenantId, id, Operations.Update, ct);
        if (forbidden is not null)
            return forbidden;

        var signers = body
            .Signers.Select(s => new DraftSignerSpec(
                s.Id,
                s.Email,
                s.FullName,
                s.PhoneNumber,
                s.Language,
                s.VerificationMethod
            ))
            .ToList();
        var draftFooterModes = FooterModeInput.ParseEach(body.Documents.Select(document => document.FooterMode));
        if (draftFooterModes.IsFailure)
            return BadRequest(draftFooterModes.Error);
        var documents = body
            .Documents.Select(
                (document, index) =>
                    new DraftDocumentSpec(
                        document.LocalId,
                        document.Id,
                        document.OriginalFileId,
                        document.Title,
                        document.Note,
                        FooterMode: draftFooterModes.Value[index]
                    )
            )
            .ToList();
        var fields = body
            .Fields.Select(f => new DraftFieldSpec(
                f.Id,
                f.SignerIndex,
                f.DocumentLocalId,
                f.Kind,
                f.Page,
                f.X,
                f.Y,
                f.Width,
                f.Height,
                f.Label,
                f.IsRequired,
                f.FontSizePt
            ))
            .ToList();

        var audienceResult = MapAudience(body.PartialCopyAudience);
        if (audienceResult.IsFailure)
            return BadRequest(new { error = audienceResult.Error.Code, message = audienceResult.Error.Message });

        var result = await bus.InvokeAsync<Result<UpsertSignatureDraftResponse>>(
            new UpsertSignatureDraftCommand(
                tenantId,
                id,
                body.ExpectedUpdatedAtUtc,
                body.Title,
                body.Description,
                body.Category,
                body.TokenExpirationHours,
                body.SendSealedDocumentToSigners,
                body.SendCertificateToSigners,
                body.AutoRemindersEnabled,
                body.ReminderIntervalHours,
                documents,
                signers,
                fields,
                body.SendPartialCopyOnEachSignature,
                audienceResult.Value,
                body.ExpirationEnabled,
                body.CertificateGenerationMode
            ),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    /// <summary>F7 — mapea el DTO público de audiencia al VO del dominio con validación.</summary>
    private static Result<PartialCopyAudience?> MapAudience(PartialCopyAudienceBody? body)
    {
        if (body is null)
            return Result.Success<PartialCopyAudience?>(null);

        if (string.Equals(body.Kind, "All", StringComparison.OrdinalIgnoreCase))
            return Result.Success<PartialCopyAudience?>(PartialCopyAudience.All());

        if (!string.Equals(body.Kind, "Specific", StringComparison.OrdinalIgnoreCase))
            return Result.Failure<PartialCopyAudience?>(
                new Error("Signature.PartialCopyAudience.KindInvalid", "Kind must be 'All' or 'Specific'.")
            );

        var specific = PartialCopyAudience.Specific(body.SignerIds ?? []);
        return specific.IsSuccess
            ? Result.Success<PartialCopyAudience?>(specific.Value)
            : Result.Failure<PartialCopyAudience?>(specific.Error);
    }

    // ---------- DELETE /signature/requests/{id} ----------
    // Borra en firme un borrador sin enviar. Enviadas/terminales no se borran (se cancelan) — lo
    // impone el dominio. Misma autoría que crear/editar un borrador (RequestCreate) + ownership.
    [HttpDelete("{id:guid}")]
    [HasPermission(SignaturePermissions.RequestCreate)]
    [RateLimit("signature.g.request_manage")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Delete([FromRoute] Guid id, CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out _))
            return Unauthorized();

        var forbidden = await CheckOwnershipAsync(tenantId, id, Operations.Update, ct);
        if (forbidden is not null)
            return forbidden;

        var result = await bus.InvokeAsync<Result>(new DeleteSignatureRequestCommand(tenantId, id), ct);
        return result.IsSuccess ? NoContent() : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    // ---------- POST /signature/requests/{id}/extend-expiration ----------
    [HttpPost("{id:guid}/extend-expiration")]
    // Extender el vencimiento tiene su propio permiso: reenviarle el correo a un firmante y darle más
    // días de validez a una solicitud no son la misma decisión.
    [HasPermission(SignaturePermissions.RequestExpire)]
    [RateLimit("signature.g.request_manage")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> ExtendExpiration(
        [FromRoute] Guid id,
        [FromBody] ExtendExpirationBody body,
        CancellationToken ct
    )
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out var userId))
            return Unauthorized();

        var forbidden = await CheckOwnershipAsync(tenantId, id, Operations.Update, ct);
        if (forbidden is not null)
            return forbidden;

        var result = await bus.InvokeAsync<Result>(
            new ExtendExpirationCommand(tenantId, id, userId, body.AdditionalHours),
            ct
        );
        return result.IsSuccess ? NoContent() : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    // ---------- POST /signature/requests/{id}/signers/{signerId}/resend ----------
    [HttpPost("{id:guid}/signers/{signerId:guid}/resend")]
    [HasPermission(SignaturePermissions.RequestResend)]
    [RateLimit("signature.g.request_manage")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> ResendSignerInvitation(
        [FromRoute] Guid id,
        [FromRoute] Guid signerId,
        CancellationToken ct
    )
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out _))
            return Unauthorized();

        var forbidden = await CheckOwnershipAsync(tenantId, id, Operations.Send, ct);
        if (forbidden is not null)
            return forbidden;

        var result = await bus.InvokeAsync<Result>(new ResendSignerInvitationCommand(tenantId, id, signerId), ct);
        return result.IsSuccess ? NoContent() : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    // ---------- GET /signature/requests/{id}/deliveries ----------
    // Entregas de documentos firmados de la solicitud (enlace propio de Signature, no shares de Documents).
    [HttpGet("{id:guid}/deliveries")]
    [HasPermission(SignaturePermissions.RequestRead)]
    [RateLimit("signature.f.request_read")]
    [ProducesResponseType<IReadOnlyList<SignedDocumentDeliveryResponse>>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> ListDeliveries([FromRoute] Guid id, CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out var userId))
            return Unauthorized();
        if (!await CanSeeRequestAsync(tenantId, id, userId, ct))
            return NotFound();

        var result = await bus.InvokeAsync<Result<IReadOnlyList<SignedDocumentDeliveryResponse>>>(
            new ListRequestDeliveriesQuery(tenantId, id),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    // ---------- POST /signature/requests/{id}/deliveries ----------
    // Emite las entregas que falten (recuperación si el evento que las dispara se perdió). Idempotente.
    [HttpPost("{id:guid}/deliveries")]
    [HasPermission(SignaturePermissions.RequestResend)]
    [RateLimit("signature.g.request_manage")]
    [ProducesResponseType<IReadOnlyList<SignedDocumentDeliveryResponse>>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> IssueDeliveries([FromRoute] Guid id, CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out var userId))
            return Unauthorized();
        if (!await CanSeeRequestAsync(tenantId, id, userId, ct))
            return NotFound();

        var forbidden = await CheckOwnershipAsync(tenantId, id, Operations.Send, ct);
        if (forbidden is not null)
            return forbidden;

        var result = await bus.InvokeAsync<Result<IReadOnlyList<SignedDocumentDeliveryResponse>>>(
            new IssueDeliveriesCommand(tenantId, id, userId),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    // ---------- POST /signature/requests/{id}/deliveries/{deliveryId}/resend ----------
    // Enlace nuevo (el anterior deja de valer) al mismo email de la entrega.
    [HttpPost("{id:guid}/deliveries/{deliveryId:guid}/resend")]
    [HasPermission(SignaturePermissions.RequestResend)]
    [RateLimit("signature.g.request_manage")]
    [ProducesResponseType<SignedDocumentDeliveryResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> ResendDelivery(
        [FromRoute] Guid id,
        [FromRoute] Guid deliveryId,
        CancellationToken ct
    )
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out var userId))
            return Unauthorized();
        if (!await CanSeeRequestAsync(tenantId, id, userId, ct))
            return NotFound();

        var forbidden = await CheckOwnershipAsync(tenantId, id, Operations.Send, ct);
        if (forbidden is not null)
            return forbidden;

        var result = await bus.InvokeAsync<Result<SignedDocumentDeliveryResponse>>(
            new ResendDeliveryCommand(tenantId, id, deliveryId, userId),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    // ---------- POST /signature/requests/{id}/deliveries/{deliveryId}/revoke ----------
    [HttpPost("{id:guid}/deliveries/{deliveryId:guid}/revoke")]
    [HasPermission(SignaturePermissions.RequestCancel)]
    [RateLimit("signature.g.request_manage")]
    [ProducesResponseType<SignedDocumentDeliveryResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> RevokeDelivery(
        [FromRoute] Guid id,
        [FromRoute] Guid deliveryId,
        CancellationToken ct
    )
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out var userId))
            return Unauthorized();
        if (!await CanSeeRequestAsync(tenantId, id, userId, ct))
            return NotFound();

        var forbidden = await CheckOwnershipAsync(tenantId, id, Operations.Cancel, ct);
        if (forbidden is not null)
            return forbidden;

        var result = await bus.InvokeAsync<Result<SignedDocumentDeliveryResponse>>(
            new RevokeDeliveryCommand(tenantId, id, deliveryId, userId),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    // Misma visibilidad que el detalle (autor / asignación de clientes): quien no ve la solicitud, no ve sus entregas.
    private async Task<bool> CanSeeRequestAsync(Guid tenantId, Guid id, Guid userId, CancellationToken ct)
    {
        var canViewAll = await permissionsSource.HasPermissionAsync(User, CustomersPermissions.ViewAll, ct);
        var request = await bus.InvokeAsync<SignatureRequestResponse?>(
            new GetSignatureRequestByIdQuery(tenantId, id, userId, canViewAll),
            ct
        );
        return request is not null;
    }

    // ---------- PUT /signature/requests/{id}/practitioner-pin ----------
    [HttpPut("{id:guid}/practitioner-pin")]
    [HasPermission(SignaturePermissions.RequestCreate)]
    [RateLimit("signature.g.request_manage")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> SetPractitionerPin(
        [FromRoute] Guid id,
        [FromBody] SetPractitionerPinBody body,
        CancellationToken ct
    )
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out var userId))
            return Unauthorized();

        var forbidden = await CheckOwnershipAsync(tenantId, id, Operations.Update, ct);
        if (forbidden is not null)
            return forbidden;

        var result = await bus.InvokeAsync<Result>(new SetPractitionerPinCommand(tenantId, id, userId, body.Pin), ct);
        return result.IsSuccess ? NoContent() : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    // ---------- DELETE /signature/requests/{id}/practitioner-pin ----------
    [HttpDelete("{id:guid}/practitioner-pin")]
    [HasPermission(SignaturePermissions.RequestCreate)]
    [RateLimit("signature.g.request_manage")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> ClearPractitionerPin([FromRoute] Guid id, CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out _))
            return Unauthorized();

        var forbidden = await CheckOwnershipAsync(tenantId, id, Operations.Update, ct);
        if (forbidden is not null)
            return forbidden;

        var result = await bus.InvokeAsync<Result>(new ClearPractitionerPinCommand(tenantId, id), ct);
        return result.IsSuccess ? NoContent() : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    // ---------- POST /signature/requests/{id}/legal-hold ----------
    [HttpPost("{id:guid}/legal-hold")]
    [HasPermission(SignaturePermissions.LegalHoldManage)]
    [RateLimit("signature.g.request_manage")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> PlaceLegalHold(
        [FromRoute] Guid id,
        [FromBody] PlaceLegalHoldBody body,
        CancellationToken ct
    )
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out var userId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result>(new PlaceLegalHoldCommand(tenantId, id, userId, body.Reason), ct);
        return result.IsSuccess ? NoContent() : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    // ---------- DELETE /signature/requests/{id}/legal-hold ----------
    [HttpDelete("{id:guid}/legal-hold")]
    [HasPermission(SignaturePermissions.LegalHoldManage)]
    [RateLimit("signature.g.request_manage")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> LiftLegalHold([FromRoute] Guid id, CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out var userId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result>(new LiftLegalHoldCommand(tenantId, id, userId), ct);
        return result.IsSuccess ? NoContent() : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    // ---------- PUT /signature/requests/{id}/preparer ----------
    [HttpPut("{id:guid}/preparer")]
    [HasPermission(SignaturePermissions.RequestCreate)]
    [RateLimit("signature.g.request_manage")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> SetPreparer(
        [FromRoute] Guid id,
        [FromBody] SetPreparerBody body,
        CancellationToken ct
    )
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out var userId))
            return Unauthorized();

        var forbidden = await CheckOwnershipAsync(tenantId, id, Operations.Update, ct);
        if (forbidden is not null)
            return forbidden;

        // A1 — el preparer es quien declara su PTIN/EFIN, y eso sale del JWT, nunca del cuerpo: si
        // viniera del body, cualquiera podría declarar a otro y después firmar en su nombre.
        var result = await bus.InvokeAsync<Result>(
            new SetPreparerCommand(tenantId, id, body.PtinOrEfin, body.DisplayName, body.TitleLabel, userId),
            ct
        );
        return result.IsSuccess ? NoContent() : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    // ---------- DELETE /signature/requests/{id}/preparer ----------
    [HttpDelete("{id:guid}/preparer")]
    [HasPermission(SignaturePermissions.RequestCreate)]
    [RateLimit("signature.g.request_manage")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> ClearPreparer([FromRoute] Guid id, CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out _))
            return Unauthorized();

        var forbidden = await CheckOwnershipAsync(tenantId, id, Operations.Update, ct);
        if (forbidden is not null)
            return forbidden;

        var result = await bus.InvokeAsync<Result>(new ClearPreparerCommand(tenantId, id), ct);
        return result.IsSuccess ? NoContent() : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    // ---------- POST /signature/requests/{id}/preparer/sign ----------
    [HttpPost("{id:guid}/preparer/sign")]
    [HasPermission(SignaturePermissions.DocumentSign)]
    [RateLimit("signature.g.request_manage")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> SignAsPreparer([FromRoute] Guid id, CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out var userId))
            return Unauthorized();

        // El preparador asignado firma aunque no sea el autor (p. ej. sucesor de un retirado): el dominio
        // ya exige que sea él. El resto sigue pasando por el chequeo de ownership.
        var existing = await signatureRequests.GetByIdAsync(tenantId, id, ct);
        if (existing?.Preparer?.UserId != userId)
        {
            var forbidden = await CheckOwnershipAsync(tenantId, id, Operations.Update, ct);
            if (forbidden is not null)
                return forbidden;
        }

        var ip = HttpContext.Connection.RemoteIpAddress?.ToString();
        var ua = Request.Headers.UserAgent.ToString();
        var result = await bus.InvokeAsync<Result>(
            new SignAsPreparerCommand(tenantId, id, userId, ip, string.IsNullOrWhiteSpace(ua) ? null : ua),
            ct
        );
        return result.IsSuccess ? NoContent() : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    // ---------- POST /signature/requests/{id}/preparer/change ----------
    // D-2 del retiro: un admin pasa el preparador de una solicitud enviada a otro empleado mientras el
    // preparador no haya firmado. Auditado en la cadena HMAC; la identidad sale del perfil del nuevo.
    [HttpPost("{id:guid}/preparer/change")]
    [HasPermission(SignaturePermissions.RequestManage)]
    [RateLimit("signature.g.request_manage")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> ChangePreparer(
        [FromRoute] Guid id,
        [FromBody] ChangePreparerBody body,
        CancellationToken ct
    )
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out var userId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result>(
            new ChangePreparerCommand(tenantId, id, body.NewPreparerUserId, userId),
            ct
        );
        return result.IsSuccess ? NoContent() : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    // ---------- GET /signature/requests/preparer-candidates ----------
    // A quién se puede pasar el preparador: empleados activos con su identidad 8879 declarada.
    [HttpGet("preparer-candidates")]
    [HasPermission(SignaturePermissions.RequestManage)]
    [RateLimit("signature.f.request_read")]
    [ProducesResponseType<IReadOnlyList<PreparerCandidateResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> PreparerCandidates(CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out _))
            return Unauthorized();

        var result = await bus.InvokeAsync<IReadOnlyList<PreparerCandidateResponse>>(
            new ListPreparerCandidatesQuery(tenantId),
            ct
        );
        return Ok(result);
    }
}
