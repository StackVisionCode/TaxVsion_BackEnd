using BuildingBlocks.Results;
using BuildingBlocks.Web.RateLimiting;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using TaxVision.Signature.Api.Requests;
using TaxVision.Signature.Application.Verification;
using Wolverine;

namespace TaxVision.Signature.Api.Controllers;

/// <summary>
/// Verificación pública de documentos sellados (página <c>/verify</c> del CRM en el subdominio de la oficina).
/// Recibe solo el SHA-256 que calculó el navegador; la oficina sale del Host resuelto por el Gateway.
/// </summary>
[ApiController]
[AllowAnonymous]
[Route("signature/verify")]
public sealed class PublicVerificationController(IMessageBus bus) : ControllerBase
{
    /// <summary>Política del catálogo de BuildingBlocks, aplicada con el limitador nativo por IP.</summary>
    public const string RateLimitPolicy = "signature.a.public_verify_by_ip";

    private const string PublicExemptReason =
        "Endpoint anonimo (sin JWT): el evaluador por niveles solo particiona por Tenant/User. La proteccion la "
        + "da el limitador nativo por IP con la politica signature.a.public_verify_by_ip del catalogo.";

    // Mismo header que fija TaxVision.Gateway.Middleware.TenantHostGuardMiddleware.
    private const string ResolvedTenantHeader = "X-Resolved-Tenant";

    // ---------- POST /signature/verify ----------
    [HttpPost]
    [RateLimitExempt(PublicExemptReason)]
    [EnableRateLimiting(RateLimitPolicy)]
    [ProducesResponseType<VerifySealedDocumentResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> Verify([FromBody] VerifyDocumentBody body, CancellationToken ct)
    {
        var result = await bus.InvokeAsync<Result<VerifySealedDocumentResponse>>(
            new VerifySealedDocumentQuery(HostTenantId(), body.Sha256),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : BadRequest(result.Error);
    }

    // Sin tenant resuelto por Host (host de sistema, localhost/dev) no hay oficina en la que buscar.
    private Guid? HostTenantId() =>
        Guid.TryParse(Request.Headers[ResolvedTenantHeader].ToString(), out var tenantId) ? tenantId : null;
}
