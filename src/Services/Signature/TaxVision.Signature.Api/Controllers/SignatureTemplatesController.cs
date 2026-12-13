using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Authorization;
using BuildingBlocks.Results;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.Identity;
using BuildingBlocks.Web.RateLimiting;
using BuildingBlocks.Web.Results;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using TaxVision.Signature.Api.Requests;
using TaxVision.Signature.Application.Requests;
using TaxVision.Signature.Application.Templates;
using TaxVision.Signature.Application.Templates.Commands.AddDocument;
using TaxVision.Signature.Application.Templates.Commands.AddSlot;
using TaxVision.Signature.Application.Templates.Commands.Archive;
using TaxVision.Signature.Application.Templates.Commands.Create;
using TaxVision.Signature.Application.Templates.Commands.Instantiate;
using TaxVision.Signature.Application.Templates.Commands.PlaceField;
using TaxVision.Signature.Application.Templates.Commands.PreparerFields;
using TaxVision.Signature.Application.Templates.Commands.PublishTemplate;
using TaxVision.Signature.Application.Templates.Commands.RemoveDocument;
using TaxVision.Signature.Application.Templates.Commands.RemoveField;
using TaxVision.Signature.Application.Templates.Commands.RemoveSlot;
using TaxVision.Signature.Application.Templates.Commands.ReorderDocuments;
using TaxVision.Signature.Application.Templates.Commands.RevertToDraft;
using TaxVision.Signature.Application.Templates.Commands.SetBaseDocument;
using TaxVision.Signature.Application.Templates.Commands.TemplatePin;
using TaxVision.Signature.Application.Templates.Commands.UpdateDefaults;
using TaxVision.Signature.Application.Templates.Commands.UpdateMetadata;
using TaxVision.Signature.Application.Templates.Commands.UpdateSlot;
using TaxVision.Signature.Application.Templates.Queries.GetById;
using TaxVision.Signature.Application.Templates.Queries.List;
using TaxVision.Signature.Domain.Requests;
using TaxVision.Signature.Domain.Templates;
using Wolverine;

namespace TaxVision.Signature.Api.Controllers;

/// <summary>
/// Endpoints staff del ciclo de vida de plantillas de firma. TenantId siempre del JWT.
/// Cada endpoint tiene su método privado por fase (extracción de identidad, invocación
/// del bus, mapeo de errores) — sin acumular responsabilidad.
/// </summary>
[ApiController]
[Route("signature/templates")]
[Authorize]
[AllowActorTypes(ActorType.TenantEmployee, ActorType.TenantAdmin, ActorType.PlatformAdmin)]
public sealed class SignatureTemplatesController(IMessageBus bus, IUserPermissionsSource permissionsSource)
    : ControllerBase
{
    // ---------- POST /signature/templates ----------
    [HttpPost]
    [HasPermission(SignaturePermissions.TemplateCreate)]
    [RateLimit("signature.g.template_manage")]
    [ProducesResponseType<SignatureTemplateResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Create([FromBody] CreateTemplateBody body, CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out var userId))
            return Unauthorized();

        var cmd = new CreateSignatureTemplateCommand(
            tenantId,
            userId,
            body.Title,
            body.Description,
            body.Category,
            body.DefaultTokenExpirationHours,
            body.RequiresSequentialSigning,
            body.RequiresConsent,
            body.GenerateCertificate,
            body.BaseDocumentFileId,
            body.SendSealedDocumentToSigners,
            body.SendCertificateToSigners,
            body.AutoRemindersEnabled,
            body.ReminderIntervalHours,
            body.SendPartialCopyOnEachSignature,
            body.PartialCopyAudienceKind,
            body.PartialCopyAudienceSlotOrders,
            body.ExpirationEnabled
        );
        var result = await bus.InvokeAsync<Result<SignatureTemplateResponse>>(cmd, ct);
        return result.IsSuccess
            ? Created($"/signature/templates/{result.Value.Id}", result.Value)
            : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    // ---------- GET /signature/templates ----------
    // Leer las plantillas es parte de preparar una solicitud, no de administrarlas: con
    // template.create el preparador no podía ni ver la lista para elegir una.
    [HttpGet]
    [HasPermission(SignaturePermissions.RequestCreate)]
    [RateLimit("signature.f.template_read")]
    [ProducesResponseType<ListTemplatesResult>(StatusCodes.Status200OK)]
    public async Task<ActionResult<ListTemplatesResult>> List(
        [FromQuery] SignatureTemplateStatus? status = null,
        [FromQuery] string? category = null,
        [FromQuery] int page = 1,
        [FromQuery] int size = 20,
        CancellationToken ct = default
    )
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out _))
            return Unauthorized();

        var result = await bus.InvokeAsync<ListTemplatesResult>(
            new ListTemplatesQuery(tenantId, status, category, page, size),
            ct
        );
        return Ok(result);
    }

    // ---------- GET /signature/templates/{id} ----------
    [HttpGet("{id:guid}")]
    [HasPermission(SignaturePermissions.RequestCreate)]
    [RateLimit("signature.f.template_read")]
    [ProducesResponseType<SignatureTemplateResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetById([FromRoute] Guid id, CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out _))
            return Unauthorized();

        var result = await bus.InvokeAsync<SignatureTemplateResponse?>(new GetTemplateByIdQuery(tenantId, id), ct);
        return result is null ? NotFound() : Ok(result);
    }

    // ---------- PUT /signature/templates/{id}/metadata ----------
    [HttpPut("{id:guid}/metadata")]
    [HasPermission(SignaturePermissions.TemplateUpdate)]
    [RateLimit("signature.g.template_manage")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> UpdateMetadata(
        [FromRoute] Guid id,
        [FromBody] UpdateTemplateMetadataBody body,
        CancellationToken ct
    )
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out _))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result>(
            new UpdateTemplateMetadataCommand(tenantId, id, body.Title, body.Description, body.Category),
            ct
        );
        return MapResult(result);
    }

    // ---------- PUT /signature/templates/{id}/defaults ----------
    [HttpPut("{id:guid}/defaults")]
    [HasPermission(SignaturePermissions.TemplateUpdate)]
    [RateLimit("signature.g.template_manage")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> UpdateDefaults(
        [FromRoute] Guid id,
        [FromBody] UpdateTemplateDefaultsBody body,
        CancellationToken ct
    )
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out _))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result>(
            new UpdateTemplateDefaultsCommand(
                tenantId,
                id,
                body.DefaultTokenExpirationHours,
                body.RequiresSequentialSigning,
                body.RequiresConsent,
                body.GenerateCertificate,
                body.SendSealedDocumentToSigners,
                body.SendCertificateToSigners,
                body.AutoRemindersEnabled,
                body.ReminderIntervalHours,
                body.SendPartialCopyOnEachSignature,
                body.PartialCopyAudienceKind,
                body.PartialCopyAudienceSlotOrders,
                body.ExpirationEnabled,
                ActorIsAdmin: User.GetActorType() is ActorType.TenantAdmin or ActorType.PlatformAdmin
            ),
            ct
        );
        return MapResult(result);
    }

    // ---------- PUT /signature/templates/{id}/practitioner-pin ----------
    [HttpPut("{id:guid}/practitioner-pin")]
    [HasPermission(SignaturePermissions.TemplateUpdate)]
    [RateLimit("signature.g.template_manage")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> SetPractitionerPin(
        [FromRoute] Guid id,
        [FromBody] SetTemplatePractitionerPinBody body,
        CancellationToken ct
    )
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out _))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result>(new SetTemplatePractitionerPinCommand(tenantId, id, body.Pin), ct);
        return MapResult(result);
    }

    // ---------- DELETE /signature/templates/{id}/practitioner-pin ----------
    [HttpDelete("{id:guid}/practitioner-pin")]
    [HasPermission(SignaturePermissions.TemplateUpdate)]
    [RateLimit("signature.g.template_manage")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> ClearPractitionerPin([FromRoute] Guid id, CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out _))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result>(new ClearTemplatePractitionerPinCommand(tenantId, id), ct);
        return MapResult(result);
    }

    // ---------- PUT /signature/templates/{id}/base-document ----------
    [HttpPut("{id:guid}/base-document")]
    [HasPermission(SignaturePermissions.TemplateUpdate)]
    [RateLimit("signature.g.template_manage")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> SetBaseDocument(
        [FromRoute] Guid id,
        [FromBody] SetTemplateBaseDocumentBody body,
        CancellationToken ct
    )
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out _))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result>(
            new SetTemplateBaseDocumentCommand(tenantId, id, body.BaseDocumentFileId),
            ct
        );
        return MapResult(result);
    }

    // ---------- POST /signature/templates/{id}/documents ----------
    [HttpPost("{id:guid}/documents")]
    [HasPermission(SignaturePermissions.TemplateUpdate)]
    [RateLimit("signature.g.template_manage")]
    [ProducesResponseType<TemplateDocumentCreatedResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<Error>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> AddDocument(
        [FromRoute] Guid id,
        [FromBody] AddTemplateDocumentBody body,
        CancellationToken ct
    )
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out _))
            return Unauthorized();
        var footerMode = FooterModeInput.Parse(body.FooterMode, FooterModeInput.DocumentInvalid);
        if (footerMode.IsFailure)
            return BadRequest(footerMode.Error);

        var result = await bus.InvokeAsync<Result<TemplateDocumentCreatedResponse>>(
            new AddTemplateDocumentCommand(tenantId, id, body.FileId, body.Title, footerMode.Value),
            ct
        );
        return result.IsSuccess
            ? Created($"/signature/templates/{id}/documents/{result.Value.Id}", result.Value)
            : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    // ---------- DELETE /signature/templates/{id}/documents/{documentId} ----------
    [HttpDelete("{id:guid}/documents/{documentId:guid}")]
    [HasPermission(SignaturePermissions.TemplateUpdate)]
    [RateLimit("signature.g.template_manage")]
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

        var result = await bus.InvokeAsync<Result>(new RemoveTemplateDocumentCommand(tenantId, id, documentId), ct);
        return MapResult(result);
    }

    // ---------- PUT /signature/templates/{id}/documents/order ----------
    [HttpPut("{id:guid}/documents/order")]
    [HasPermission(SignaturePermissions.TemplateUpdate)]
    [RateLimit("signature.g.template_manage")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<Error>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> ReorderDocuments(
        [FromRoute] Guid id,
        [FromBody] ReorderTemplateDocumentsBody body,
        CancellationToken ct
    )
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out _))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result>(
            new ReorderTemplateDocumentsCommand(tenantId, id, body.DocumentIds),
            ct
        );
        return MapResult(result);
    }

    // ---------- POST /signature/templates/{id}/slots ----------
    [HttpPost("{id:guid}/slots")]
    [HasPermission(SignaturePermissions.TemplateUpdate)]
    [RateLimit("signature.g.template_manage")]
    [ProducesResponseType<TemplateSlotCreatedResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> AddSlot(
        [FromRoute] Guid id,
        [FromBody] AddTemplateSlotBody body,
        CancellationToken ct
    )
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out _))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result<TemplateSlotCreatedResponse>>(
            new AddTemplateSlotCommand(tenantId, id, body.Role, body.DefaultLanguage, body.RequiredVerificationMethod),
            ct
        );
        return result.IsSuccess
            ? Created($"/signature/templates/{id}/slots/{result.Value.Id}", result.Value)
            : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    // ---------- PUT /signature/templates/{id}/slots/{slotOrder} ----------
    [HttpPut("{id:guid}/slots/{slotOrder:int}")]
    [HasPermission(SignaturePermissions.TemplateUpdate)]
    [RateLimit("signature.g.template_manage")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> UpdateSlot(
        [FromRoute] Guid id,
        [FromRoute] int slotOrder,
        [FromBody] UpdateTemplateSlotBody body,
        CancellationToken ct
    )
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out _))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result>(
            new UpdateTemplateSlotCommand(
                tenantId,
                id,
                slotOrder,
                body.Role,
                body.DefaultLanguage,
                body.RequiredVerificationMethod
            ),
            ct
        );
        return MapResult(result);
    }

    // ---------- DELETE /signature/templates/{id}/slots/{slotOrder} ----------
    [HttpDelete("{id:guid}/slots/{slotOrder:int}")]
    [HasPermission(SignaturePermissions.TemplateUpdate)]
    [RateLimit("signature.g.template_manage")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> RemoveSlot([FromRoute] Guid id, [FromRoute] int slotOrder, CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out _))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result>(new RemoveTemplateSlotCommand(tenantId, id, slotOrder), ct);
        return MapResult(result);
    }

    // ---------- POST /signature/templates/{id}/fields ----------
    [HttpPost("{id:guid}/fields")]
    [HasPermission(SignaturePermissions.TemplateUpdate)]
    [RateLimit("signature.g.template_manage")]
    [ProducesResponseType<TemplateFieldCreatedResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> PlaceField(
        [FromRoute] Guid id,
        [FromBody] PlaceTemplateFieldBody body,
        CancellationToken ct
    )
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out _))
            return Unauthorized();

        var cmd = new PlaceTemplateFieldCommand(
            tenantId,
            id,
            body.TemplateDocumentId,
            body.SlotOrder,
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
        var result = await bus.InvokeAsync<Result<TemplateFieldCreatedResponse>>(cmd, ct);
        return result.IsSuccess
            ? Created($"/signature/templates/{id}/fields/{result.Value.Id}", result.Value)
            : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    // ---------- DELETE /signature/templates/{id}/fields/{fieldId} ----------
    [HttpDelete("{id:guid}/fields/{fieldId:guid}")]
    [HasPermission(SignaturePermissions.TemplateUpdate)]
    [RateLimit("signature.g.template_manage")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> RemoveField([FromRoute] Guid id, [FromRoute] Guid fieldId, CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out _))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result>(new RemoveTemplateFieldCommand(tenantId, id, fieldId), ct);
        return MapResult(result);
    }

    // ---------- POST /signature/templates/{id}/preparer-fields ----------
    // Predefine el campo de firma del preparador; "from template" lo hereda en la solicitud.
    [HttpPost("{id:guid}/preparer-fields")]
    [HasPermission(SignaturePermissions.TemplateUpdate)]
    [RateLimit("signature.g.template_manage")]
    [ProducesResponseType<TemplatePreparerFieldCreatedResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> PlacePreparerField(
        [FromRoute] Guid id,
        [FromBody] PlaceTemplatePreparerFieldBody body,
        CancellationToken ct
    )
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out _))
            return Unauthorized();

        var cmd = new PlaceTemplatePreparerFieldCommand(
            tenantId,
            id,
            body.TemplateDocumentId,
            body.Kind,
            body.Page,
            body.X,
            body.Y,
            body.Width,
            body.Height,
            body.Label
        );
        var result = await bus.InvokeAsync<Result<TemplatePreparerFieldCreatedResponse>>(cmd, ct);
        return result.IsSuccess
            ? Created($"/signature/templates/{id}/preparer-fields/{result.Value.Id}", result.Value)
            : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    // ---------- DELETE /signature/templates/{id}/preparer-fields/{fieldId} ----------
    [HttpDelete("{id:guid}/preparer-fields/{fieldId:guid}")]
    [HasPermission(SignaturePermissions.TemplateUpdate)]
    [RateLimit("signature.g.template_manage")]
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

        var result = await bus.InvokeAsync<Result>(new RemoveTemplatePreparerFieldCommand(tenantId, id, fieldId), ct);
        return MapResult(result);
    }

    // ---------- POST /signature/templates/{id}/publish ----------
    [HttpPost("{id:guid}/publish")]
    [HasPermission(SignaturePermissions.TemplateUpdate)]
    [RateLimit("signature.g.template_manage")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Publish([FromRoute] Guid id, CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out _))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result>(new PublishTemplateCommand(tenantId, id), ct);
        return MapResult(result);
    }

    // ---------- POST /signature/templates/{id}/revert-to-draft ----------
    [HttpPost("{id:guid}/revert-to-draft")]
    [HasPermission(SignaturePermissions.TemplateUpdate)]
    [RateLimit("signature.g.template_manage")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> RevertToDraft([FromRoute] Guid id, CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out _))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result>(new RevertTemplateToDraftCommand(tenantId, id), ct);
        return MapResult(result);
    }

    // ---------- POST /signature/templates/{id}/archive ----------
    [HttpPost("{id:guid}/archive")]
    [HasPermission(SignaturePermissions.TemplateDelete)]
    [RateLimit("signature.g.template_manage")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Archive([FromRoute] Guid id, CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out _))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result>(new ArchiveTemplateCommand(tenantId, id), ct);
        return MapResult(result);
    }

    // ---------- POST /signature/templates/{id}/instantiate ----------
    [HttpPost("{id:guid}/instantiate")]
    [HasPermission(SignaturePermissions.RequestCreate)]
    [RateLimit("signature.g.request_create")]
    [ProducesResponseType<SignatureRequestResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Instantiate(
        [FromRoute] Guid id,
        [FromBody] InstantiateTemplateBody body,
        CancellationToken ct
    )
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out var userId))
            return Unauthorized();

        var isAdmin = User.GetActorType() is ActorType.TenantAdmin or ActorType.PlatformAdmin;
        // F4: el claim habilita la firma propia al instanciar; sin él, cae a la de oficina.
        var canSignOwn = isAdmin || await permissionsSource.HasPermissionAsync(User, SignaturePermissions.SignOwn, ct);
        var cmd = new CreateSignatureRequestFromTemplateCommand(
            tenantId,
            userId,
            id,
            body.OriginalFileId,
            body.SlotBindings,
            body.DescriptionOverride,
            canSignOwn,
            body.Documents
        );
        var result = await bus.InvokeAsync<Result<SignatureRequestResponse>>(cmd, ct);
        return result.IsSuccess
            ? Created($"/signature/requests/{result.Value.Id}", result.Value)
            : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    // ------------------------------------------------------------------
    // Métodos privados: cada uno una única responsabilidad
    // ------------------------------------------------------------------

    private IActionResult MapResult(Result result) =>
        result.IsSuccess ? NoContent() : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
}
