using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Results;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.RateLimiting;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaxVision.Auth.Api.Common;
using TaxVision.Auth.Application.Terms.Commands;
using TaxVision.Auth.Application.Terms.Personal;
using TaxVision.Auth.Application.Terms.Queries;
using TaxVision.Auth.Domain.Terms;
using Wolverine;

namespace TaxVision.Auth.Api.Controllers;

/// <summary>Fase L1.4 — aceptacion del ToS/AUP vigente. Todos ven el estado, pero acepta solo el
/// administrador de la oficina (SP-23, D-23): la aceptacion vale por toda la oficina. El Landing (surface=account) tambien debe poder aceptar: su gate de ToS llama a este
/// endpoint tras el takeover; sin [AllowSurface(Account)] el SurfaceAuthorizationFilter responde 403 y
/// deja al admin encerrado sin poder desbloquearse.</summary>
[ApiController]
[Route("auth/tenant/terms")]
[Authorize]
[AllowActorTypes(ActorType.TenantEmployee, ActorType.TenantAdmin, ActorType.CustomerPortal, ActorType.PlatformAdmin)]
public sealed class TermsController(IMessageBus bus) : ControllerBase
{
    [HttpGet("status")]
    [AllowSurface(AccessSurface.Account)]
    [RateLimit("auth.f.terms_read")]
    [ProducesResponseType<TermsAcceptanceStatusResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Status(CancellationToken ct)
    {
        if (!User.TryGetTenantId(out var tenantId))
            return Unauthorized();

        var result = await bus.InvokeAsync<TermsAcceptanceStatusResponse>(
            new GetTermsAcceptanceStatusQuery(tenantId),
            ct
        );
        return Ok(result);
    }

    [HttpPost("accept")]
    [AllowSurface(AccessSurface.Account)]
    [AllowActorTypes(ActorType.TenantAdmin)]
    [DenyPlatformAdmin]
    [RateLimit("auth.g.terms_accept")]
    [ProducesResponseType<TermsAcceptanceResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Accept(CancellationToken ct)
    {
        if (!User.TryGetTenantId(out var tenantId) || !User.TryGetUserId(out var userId))
            return Unauthorized();

        var result = await bus.InvokeAsync<TermsAcceptanceResponse>(new AcceptTermsCommand(tenantId, userId), ct);
        return Ok(result);
    }

    /// <summary>F0-18: el texto que acepta quien pregunta (personal o portal); aceptado si no hay nada que pedirle.</summary>
    [HttpGet("mine")]
    [RateLimit("auth.f.terms_read")]
    [ProducesResponseType<MyTermsStatusResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Mine(CancellationToken ct)
    {
        if (!PersonalTermsUser.TryRead(User, out var person))
            return Ok(MyTermsStatusResponse.NothingToAccept);

        return Ok(
            await bus.InvokeAsync<MyTermsStatusResponse>(
                new GetMyTermsStatusQuery(person.TenantId, person.UserId, person.ActorType),
                ct
            )
        );
    }

    /// <summary>F0-18: solo dice qué versión leyó; IP, navegador, equipo y sesión los pone el servidor.</summary>
    [HttpPost("mine/accept")]
    [AllowActorTypes(ActorType.TenantEmployee, ActorType.TenantAdmin, ActorType.CustomerPortal)]
    [DenyPlatformAdmin]
    [RateLimit("auth.g.terms_accept")]
    [ProducesResponseType<TermsAcceptanceReceipt>(StatusCodes.Status200OK)]
    public async Task<IActionResult> AcceptMine(AcceptMyTermsRequest request, CancellationToken ct)
    {
        if (!User.TryGetSessionId(out var sessionId))
            return Unauthorized();
        if (!PersonalTermsUser.TryRead(User, out var person))
            return Conflict(PersonalTerms.NotYours);

        var result = await bus.InvokeAsync<Result<TermsAcceptanceReceipt>>(
            new AcceptMyTermsCommand(
                person.TenantId,
                person.UserId,
                person.ActorType,
                sessionId,
                request.TermsVersionId
            ),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : Conflict(result.Error);
    }
}

public sealed record AcceptMyTermsRequest(Guid TermsVersionId);
