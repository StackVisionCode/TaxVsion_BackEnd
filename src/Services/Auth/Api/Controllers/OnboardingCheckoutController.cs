using BuildingBlocks.Results;
using BuildingBlocks.Web.RateLimiting;
using BuildingBlocks.Web.Results;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using TaxVision.Auth.Api.Common;
using TaxVision.Auth.Onboarding.Application.Abstractions;
using TaxVision.Auth.Onboarding.Application.PaymentOptions;
using TaxVision.Auth.Onboarding.Application.Pricing;
using TaxVision.Auth.Onboarding.Application.Sessions;
using TaxVision.Auth.Onboarding.Application.TenantOnboardings.Commands;
using TaxVision.Auth.Onboarding.Domain.TenantOnboardings;
using Wolverine;

namespace TaxVision.Auth.Api.Controllers;

/// <summary>PayFlow entry point: creates the pre-tenant onboarding and starts checkout.</summary>
[ApiController]
[Route("onboarding")]
public sealed class OnboardingCheckoutController(
    IMessageBus bus,
    OnboardingSessionService sessions,
    IOnboardingReturnReferenceStore returnReferences,
    OnboardingCodeAttemptGuard codeAttempts
) : ControllerBase
{
    public sealed record CreateOnboardingRequest(
        string Email,
        string FirstName,
        string LastName,
        string? Phone,
        Guid PlanId,
        Guid EmailVerificationChallengeId,
        string? BillingCycle = null,
        // 2026-10-16: la landing lo pide ("renovar automáticamente") pero sin este campo el flag se
        // tiraba y el TenantBillingPreference nunca se creaba. En Manage Subscription después el
        // toggle salía en OFF pidiendo activarlo, pese a que el user ya había consentido y Stripe ya
        // tenía el mandate guardado (SetupFutureUsage=off_session).
        bool AutoRenew = false,
        // P7: zona del navegador (Intl); el recibo del pago la usa. Opcional.
        string? TimeZoneId = null,
        // PRC-08: idioma con el que se registró en el landing (en | es); el recibo del alta sale en él. Opcional.
        string? Language = null,
        // D-65: el texto exacto de la casilla de cobro automático que mostró el landing.
        string? AutoRenewConsentText = null,
        // PW-24 (D-20): Términos aceptados antes del pago.
        bool TermsAccepted = false,
        Guid? TermsVersionId = null
    );

    [HttpPost]
    [AllowAnonymous]
    [EnableRateLimiting("onboarding-create")]
    [RateLimitExempt("Anonymous onboarding checkout creation keeps the native limiter; no JWT exists yet.")]
    [ProducesResponseType<CreateOnboardingResponse>(StatusCodes.Status201Created)]
    public async Task<IActionResult> Create(CreateOnboardingRequest request, CancellationToken ct)
    {
        var sessionToken = OnboardingSessionHttp.ReadToken(Request);
        var sessionResult = await ValidateSessionForChallengeAsync(
            sessionToken,
            request.Email,
            request.EmailVerificationChallengeId,
            ct
        );
        if (sessionResult.IsFailure)
            return StatusCode(sessionResult.Error.ToHttpStatusCode(), sessionResult.Error);

        var result = await bus.InvokeAsync<Result<CreateOnboardingResponse>>(
            new CreateOnboardingCommand(
                request.Email,
                request.FirstName,
                request.LastName,
                request.Phone,
                request.PlanId,
                request.EmailVerificationChallengeId,
                request.BillingCycle,
                request.AutoRenew,
                request.TimeZoneId,
                request.Language,
                new AutoRenewConsent(
                    request.AutoRenewConsentText,
                    HttpContext.Connection.RemoteIpAddress?.ToString(),
                    Request.Headers.UserAgent.ToString()
                ),
                request.TermsAccepted,
                request.TermsVersionId,
                HttpContext.Connection.RemoteIpAddress?.ToString(),
                Request.Headers.UserAgent.ToString()
            ),
            ct
        );

        if (result.IsFailure)
            return StatusCode(result.Error.ToHttpStatusCode(), result.Error);

        await sessions.BindOnboardingAsync(
            sessionToken!,
            sessionResult.Value,
            result.Value.OnboardingId,
            DateTime.UtcNow,
            ct
        );

        return StatusCode(StatusCodes.Status201Created, result.Value);
    }

    public sealed record StartCheckoutRequest(
        Guid OnboardingId,
        string PayerEmail,
        string SuccessUrl,
        string CancelUrl,
        string? Provider = null,
        string? Method = null,
        string? ReferralCode = null,
        string? PromoCode = null,
        string? GiftCode = null,
        // Canal y envío por los que llegó el referido (el enlace compartido lleva ?ch=&sid=). Solo atribución.
        string? ReferralChannel = null,
        Guid? ReferralShareId = null
    );

    [HttpPost("checkout")]
    [AllowAnonymous]
    [EnableRateLimiting("onboarding-checkout")]
    [RateLimitExempt("Anonymous onboarding checkout start keeps the native limiter; no JWT exists yet.")]
    [ProducesResponseType<StartOnboardingCheckoutResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Checkout(StartCheckoutRequest request, CancellationToken ct)
    {
        var sessionResult = await ValidateSessionForCheckoutAsync(
            OnboardingSessionHttp.ReadToken(Request),
            request.OnboardingId,
            request.PayerEmail,
            ct
        );
        if (sessionResult.IsFailure)
            return StatusCode(sessionResult.Error.ToHttpStatusCode(), sessionResult.Error);

        // D-63: una sesión bloqueada por códigos fallidos no paga con códigos hasta que termine el bloqueo.
        var withCodes = !string.IsNullOrWhiteSpace(request.PromoCode) || !string.IsNullOrWhiteSpace(request.GiftCode);
        if (
            withCodes
            && await codeAttempts.IsLockedAsync(OnboardingSessionHttp.ReadToken(Request)!, DateTime.UtcNow, ct)
        )
            return StatusCode(StatusCodes.Status429TooManyRequests, OnboardingCodeAttemptGuard.Locked);

        var result = await bus.InvokeAsync<Result<StartOnboardingCheckoutResponse>>(
            new StartOnboardingCheckoutCommand(
                request.OnboardingId,
                request.PayerEmail,
                request.SuccessUrl,
                request.CancelUrl,
                string.IsNullOrWhiteSpace(request.Provider) ? "Stripe" : request.Provider,
                string.IsNullOrWhiteSpace(request.Method) ? "Card" : request.Method,
                ReferralCode: request.ReferralCode,
                PromoCode: request.PromoCode,
                GiftCode: request.GiftCode,
                ReferralChannel: request.ReferralChannel,
                ReferralShareId: request.ReferralShareId
            ),
            ct
        );

        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    public sealed record ResumeCheckoutRequest(
        string Reference,
        string SuccessUrl,
        string CancelUrl,
        string? Provider = null,
        string? Method = null
    );

    /// <summary>Reanuda el pago de un onboarding fallido desde el link del email de "pago fallido". La
    /// referencia opaca (hash→onboardingId en Redis, TTL = ventana de reintento) ES la autorización: no
    /// exige la cookie de sesión, así el comprador puede abrir el link en otro navegador o dispositivo.
    /// No es credencial de registro; solo permite recobrar el pago del mismo onboarding (sin doble cobro,
    /// reusando el SaaSPayment del lado de PaymentApp), respetando el tope+ventana de reintento.</summary>
    [HttpPost("resume-checkout")]
    [AllowAnonymous]
    [EnableRateLimiting("onboarding-checkout")]
    [RateLimitExempt(
        "Anonymous onboarding checkout resume keeps the native limiter; the opaque reference is the authorization."
    )]
    [ProducesResponseType<StartOnboardingCheckoutResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> ResumeCheckout(ResumeCheckoutRequest request, CancellationToken ct)
    {
        if (await returnReferences.ResolveAsync(request.Reference, ct) is not { } onboardingId)
            return StatusCode(
                StatusCodes.Status410Gone,
                new Error("Onboarding.ResumeReferenceExpired", "The retry link has expired. Please start again.")
            );

        var result = await bus.InvokeAsync<Result<StartOnboardingCheckoutResponse>>(
            new StartOnboardingCheckoutCommand(
                onboardingId,
                PayerEmail: string.Empty,
                request.SuccessUrl,
                request.CancelUrl,
                string.IsNullOrWhiteSpace(request.Provider) ? "Stripe" : request.Provider,
                string.IsNullOrWhiteSpace(request.Method) ? "Card" : request.Method
            ),
            ct
        );

        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    /// <summary>OBF-2.5 — resend end-user del email "completa tu oficina" para el fallback del landing
    /// cuando el cliente volvió desde otro dispositivo y no vio el link al liquidar el pago. Autenticado
    /// por reference (mismo primitive del resume) + rate limit nativo + cooldown de 60s por aggregate.</summary>
    [HttpPost("resume/{reference}/resend-registration-email")]
    [AllowAnonymous]
    [EnableRateLimiting("onboarding-status")]
    [RateLimitExempt("Anonymous resend end-user: usa el limiter nativo por reference+IP.")]
    public async Task<IActionResult> ResendRegistrationEmailPublic(string reference, CancellationToken ct)
    {
        if (await returnReferences.ResolveAsync(reference, ct) is not { } onboardingId)
            return StatusCode(
                StatusCodes.Status410Gone,
                new Error("Onboarding.ResumeReferenceExpired", "The retry link has expired. Please start again.")
            );

        var result = await bus.InvokeAsync<Result>(new ResendRegistrationEmailPublicCommand(onboardingId), ct);
        return result.IsSuccess ? Ok() : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    public sealed record CancelOnboardingRequest(string? Reason = null);

    public sealed record ReconcilePaymentRequest(string? Reference = null);

    [HttpGet("payment-options")]
    [AllowAnonymous]
    [EnableRateLimiting("onboarding-status")]
    [RateLimitExempt("Anonymous onboarding payment-options keeps the native limiter; a post-OTP session is required.")]
    [ProducesResponseType<OnboardingPaymentOptionsResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> PaymentOptions(
        [FromQuery] Guid planId,
        [FromQuery] string? billingCycle,
        [FromQuery] string? currency,
        CancellationToken ct
    )
    {
        var sessionResult = await sessions.ValidateAsync(OnboardingSessionHttp.ReadToken(Request), DateTime.UtcNow, ct);
        if (sessionResult.IsFailure)
            return StatusCode(sessionResult.Error.ToHttpStatusCode(), sessionResult.Error);

        var result = await bus.InvokeAsync<Result<OnboardingPaymentOptionsResponse>>(
            new GetOnboardingPaymentOptionsQuery(
                planId,
                string.IsNullOrWhiteSpace(billingCycle) ? "Monthly" : billingCycle,
                currency
            ),
            ct
        );

        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    public sealed record PricingPreviewRequest(
        Guid PlanId,
        string? BillingCycle = null,
        string? PromoCode = null,
        string? GiftCode = null
    );

    /// <summary>
    /// Vista previa del precio con los códigos (gift/promo) antes de pagar: bruto → descuento → neto y si cada código
    /// sirve. Cotiza sin reservar. Exige la misma sesión post-OTP que <c>payment-options</c>.
    /// D-63 (PW-21): los códigos van en el cuerpo (no en la URL) y 10 que no sirven bloquean la sesión 15 minutos.
    /// </summary>
    [HttpPost("pricing-preview")]
    [AllowAnonymous]
    [EnableRateLimiting("onboarding-status")]
    [RateLimitExempt("Anonymous onboarding pricing preview keeps the native limiter; a post-OTP session is required.")]
    [ProducesResponseType<OnboardingPricingPreview>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> PricingPreview(PricingPreviewRequest request, CancellationToken ct)
    {
        var token = OnboardingSessionHttp.ReadToken(Request);
        var nowUtc = DateTime.UtcNow;
        var sessionResult = await sessions.ValidateAsync(token, nowUtc, ct);
        if (sessionResult.IsFailure)
            return StatusCode(sessionResult.Error.ToHttpStatusCode(), sessionResult.Error);
        if (await codeAttempts.IsLockedAsync(token!, nowUtc, ct))
            return StatusCode(StatusCodes.Status429TooManyRequests, OnboardingCodeAttemptGuard.Locked);

        var result = await bus.InvokeAsync<Result<OnboardingPricingPreview>>(
            new GetOnboardingPricingPreviewQuery(
                request.PlanId,
                string.IsNullOrWhiteSpace(request.BillingCycle) ? "Monthly" : request.BillingCycle,
                request.PromoCode,
                request.GiftCode,
                sessionResult.Value.Email
            ),
            ct
        );

        if (result.IsSuccess && result.Value.Lines.Any(line => !line.Valid))
            await codeAttempts.RecordFailureAsync(token!, nowUtc, ct);
        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    [HttpPost("reconcile-payment")]
    [AllowAnonymous]
    [EnableRateLimiting("onboarding-payment-poll")]
    [RateLimitExempt(
        "Anonymous onboarding payment reconcile keeps the native limiter; a bound post-OTP session is required."
    )]
    [ProducesResponseType<ReconcileOnboardingPaymentResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> ReconcilePayment(ReconcilePaymentRequest? request, CancellationToken ct)
    {
        var sessionResult = await sessions.ValidateAsync(OnboardingSessionHttp.ReadToken(Request), DateTime.UtcNow, ct);

        // Camino preferido: cookie de sesión (segura, no viaja en la URL). Devuelve estado + registrationUrl.
        if (sessionResult.IsSuccess && sessionResult.Value.OnboardingId is { } cookieOnboardingId)
            return await ReconcileAsync(cookieOnboardingId, includeRegistrationUrl: true, ct);

        // Fallback: referencia de retorno del successUrl (otro navegador/incógnito/cookies bloqueadas).
        // Solo estado — nunca la registrationUrl (que sigue llegando por email).
        if (!string.IsNullOrWhiteSpace(request?.Reference))
        {
            var referencedOnboardingId = await returnReferences.ResolveAsync(request.Reference, ct);
            if (referencedOnboardingId is { } onboardingId)
                return await ReconcileAsync(onboardingId, includeRegistrationUrl: false, ct);
        }

        var error = sessionResult.IsFailure
            ? sessionResult.Error
            : new Error("Onboarding.SessionOnboardingMismatch", "Onboarding session onboarding id does not match.");
        return StatusCode(error.ToHttpStatusCode(), error);
    }

    private async Task<IActionResult> ReconcileAsync(
        Guid onboardingId,
        bool includeRegistrationUrl,
        CancellationToken ct
    )
    {
        var result = await bus.InvokeAsync<Result<ReconcileOnboardingPaymentResponse>>(
            new ReconcileOnboardingPaymentCommand(onboardingId, includeRegistrationUrl),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    [HttpPost("{onboardingId:guid}/cancel")]
    [AllowAnonymous]
    [EnableRateLimiting("onboarding-cancel")]
    [RateLimitExempt("Anonymous onboarding cancellation keeps the native limiter; no JWT exists yet.")]
    public async Task<IActionResult> Cancel(Guid onboardingId, CancelOnboardingRequest? request, CancellationToken ct)
    {
        var sessionResult = await ValidateBoundSessionAsync(OnboardingSessionHttp.ReadToken(Request), onboardingId, ct);
        if (sessionResult.IsFailure)
            return StatusCode(sessionResult.Error.ToHttpStatusCode(), sessionResult.Error);

        var result = await bus.InvokeAsync<Result>(new CancelOnboardingCommand(onboardingId, request?.Reason), ct);
        return result.IsSuccess ? NoContent() : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    private async Task<Result<OnboardingSession>> ValidateSessionForChallengeAsync(
        string? sessionToken,
        string email,
        Guid challengeId,
        CancellationToken ct
    )
    {
        var session = await sessions.ValidateAsync(sessionToken, DateTime.UtcNow, ct);
        if (session.IsFailure)
            return session;

        var matches = sessions.EnsureMatches(session.Value, email, challengeId);
        return matches.IsSuccess ? session : Result.Failure<OnboardingSession>(matches.Error);
    }

    private async Task<Result<OnboardingSession>> ValidateSessionForCheckoutAsync(
        string? sessionToken,
        Guid onboardingId,
        string email,
        CancellationToken ct
    )
    {
        var session = await sessions.ValidateAsync(sessionToken, DateTime.UtcNow, ct);
        if (session.IsFailure)
            return session;

        var matches = sessions.EnsureMatches(session.Value, onboardingId, email);
        return matches.IsSuccess ? session : Result.Failure<OnboardingSession>(matches.Error);
    }

    private async Task<Result<OnboardingSession>> ValidateBoundSessionAsync(
        string? sessionToken,
        Guid onboardingId,
        CancellationToken ct
    )
    {
        var session = await sessions.ValidateAsync(sessionToken, DateTime.UtcNow, ct);
        if (session.IsFailure)
            return session;

        var matches = sessions.EnsureBoundTo(session.Value, onboardingId);
        return matches.IsSuccess ? session : Result.Failure<OnboardingSession>(matches.Error);
    }
}
