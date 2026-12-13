using System.Globalization;
using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Authorization;
using BuildingBlocks.Results;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.Identity;
using BuildingBlocks.Web.Platform;
using BuildingBlocks.Web.RateLimiting;
using BuildingBlocks.Web.Results;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaxVision.Campaigns.Application.Consent;
using Wolverine;

namespace TaxVision.Campaigns.Api.Controllers;

/// <summary>Cambio de la política de consentimiento. Lo vacío no cambia; las horas van en HH:mm.</summary>
public sealed record ChangeMarketingConsentPolicyRequest(
    string? Reason,
    bool? SmsProofRequired = null,
    string? SmsWindowOpens = null,
    string? SmsWindowCloses = null,
    string? FallbackWindowOpens = null,
    string? FallbackWindowCloses = null,
    int? PurgedProofRetentionYears = null
);

/// <summary>
/// F1-04 (D-74): política de consentimiento de marketing de la plataforma (prueba de SMS, franja de SMS, franja de
/// respaldo y, D-79, años que se guarda la prueba de una oficina purgada). Solo PlatformAdmin; quien cambia sale del JWT y cada cambio queda en el historial y en la auditoría.
/// </summary>
[ApiController]
[Route("campaigns/platform/marketing-consent-policy")]
[Authorize]
[AllowActorTypes(ActorType.PlatformAdmin)]
public sealed class MarketingConsentPolicyAdminController(IMessageBus bus) : ControllerBase
{
    private const int DefaultHistory = 50;

    public static readonly Error TimeInvalid = new(
        "Campaigns.MarketingConsentPolicy.TimeInvalid",
        "Times must use the HH:mm format, like 09:00."
    );

    [HttpGet]
    [HasPermission(PlatformPermissions.ConfigRead)]
    [RateLimit("campaigns.f.get")]
    [ProducesResponseType<MarketingConsentPolicyResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Get(CancellationToken ct) =>
        Ok(await bus.InvokeAsync<MarketingConsentPolicyResponse>(new GetMarketingConsentPolicyQuery(), ct));

    [HttpGet("history")]
    [HasPermission(PlatformPermissions.ConfigRead)]
    [RateLimit("campaigns.f.get")]
    [ProducesResponseType<IReadOnlyList<MarketingConsentPolicyChangeItem>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> History([FromQuery] int take, CancellationToken ct) =>
        Ok(
            await bus.InvokeAsync<IReadOnlyList<MarketingConsentPolicyChangeItem>>(
                new ListMarketingConsentPolicyChangesQuery(take > 0 ? take : DefaultHistory),
                ct
            )
        );

    // Sin permiso propio todavía: usa el de las políticas de plataforma, como la de Push e In-App.
    [HttpPut]
    [HasPermission(PlatformPermissions.QuotaPolicyManage)]
    [RateLimit("campaigns.g.create")]
    [ProducesResponseType<MarketingConsentPolicyResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Change(ChangeMarketingConsentPolicyRequest request, CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out _, out var actorUserId))
            return Unauthorized();
        if (
            !TryParseTime(request.SmsWindowOpens, out var smsOpens)
            || !TryParseTime(request.SmsWindowCloses, out var smsCloses)
            || !TryParseTime(request.FallbackWindowOpens, out var fallbackOpens)
            || !TryParseTime(request.FallbackWindowCloses, out var fallbackCloses)
        )
            return BadRequest(TimeInvalid);

        var result = await bus.InvokeAsync<Result<MarketingConsentPolicyResponse>>(
            new ChangeMarketingConsentPolicyCommand(
                request.Reason,
                actorUserId,
                request.SmsProofRequired,
                smsOpens,
                smsCloses,
                fallbackOpens,
                fallbackCloses,
                HttpContext.GetPlatformOperatorStamp(),
                request.PurgedProofRetentionYears
            ),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    private static bool TryParseTime(string? value, out TimeOnly? time)
    {
        time = null;
        if (string.IsNullOrWhiteSpace(value))
            return true;
        if (!TimeOnly.TryParseExact(value, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
            return false;
        time = parsed;
        return true;
    }
}
