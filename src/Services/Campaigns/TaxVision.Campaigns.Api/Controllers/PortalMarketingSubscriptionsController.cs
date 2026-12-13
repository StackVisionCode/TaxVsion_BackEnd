using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Results;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.RateLimiting;
using BuildingBlocks.Web.Results;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaxVision.Campaigns.Application.Portal;
using TaxVision.Campaigns.Domain.Campaigns;
using Wolverine;

namespace TaxVision.Campaigns.Api.Controllers;

/// <summary>
/// PB-13 (D-75): el cliente del portal apaga o vuelve a encender los correos y SMS de las campañas de su oficina.
/// Solo <see cref="ActorType.CustomerPortal"/>; el cliente sale del token y su correo y teléfono, de su ficha.
/// </summary>
[ApiController]
[Route("campaigns/portal/subscriptions")]
[Authorize]
[AllowActorTypes(ActorType.CustomerPortal)]
public sealed class PortalMarketingSubscriptionsController(IMessageBus bus, IPortalCustomerContactClient customers)
    : ControllerBase
{
    /// <summary>Encender pide el texto que se le mostró al cliente: es la prueba de consentimiento.</summary>
    public sealed record SetPortalSubscriptionRequest(CampaignChannel Channel, bool Subscribed, string? DisclosureText);

    private static readonly Error ContactUnavailable = new(
        "Campaigns.PortalContactUnavailable",
        "We couldn't read your contact details. Try again."
    );

    [HttpGet]
    [RateLimit("campaigns.f.get")]
    [ProducesResponseType<PortalMarketingSubscriptionsResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Get(CancellationToken ct)
    {
        if (!User.TryGetTenantId(out var tenantId) || !User.TryGetCustomerId(out _))
            return Unauthorized();
        var contact = await customers.GetAsync(ExtractBearerToken(), ct);
        if (contact is null)
            return StatusCode(StatusCodes.Status503ServiceUnavailable, ContactUnavailable);

        var result = await bus.InvokeAsync<PortalMarketingSubscriptionsResponse>(
            new GetPortalMarketingSubscriptionsQuery(tenantId, contact),
            ct
        );
        return Ok(result);
    }

    [HttpPut]
    [RateLimit("campaigns.g.create")]
    [ProducesResponseType<PortalMarketingSubscriptionsResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Set([FromBody] SetPortalSubscriptionRequest request, CancellationToken ct)
    {
        if (
            !User.TryGetTenantId(out var tenantId)
            || !User.TryGetUserId(out var userId)
            || !User.TryGetCustomerId(out var customerId)
        )
            return Unauthorized();
        var contact = await customers.GetAsync(ExtractBearerToken(), ct);
        if (contact is null)
            return StatusCode(StatusCodes.Status503ServiceUnavailable, ContactUnavailable);

        var result = await bus.InvokeAsync<Result<PortalMarketingSubscriptionsResponse>>(
            new SetPortalMarketingSubscriptionCommand(
                tenantId,
                customerId,
                userId,
                contact,
                request.Channel,
                request.Subscribed,
                request.DisclosureText
            ),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    private string? ExtractBearerToken()
    {
        var header = Request.Headers.Authorization.ToString();
        const string prefix = "Bearer ";
        if (string.IsNullOrWhiteSpace(header))
            return null;
        return header.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            ? header[prefix.Length..].Trim()
            : header.Trim();
    }
}
