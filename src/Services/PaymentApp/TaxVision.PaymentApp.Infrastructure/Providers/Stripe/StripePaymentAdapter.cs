using System.Diagnostics;
using System.Net;
using BuildingBlocks.Results;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Stripe;
using TaxVision.PaymentApp.Application.Abstractions;
using TaxVision.PaymentApp.Application.Abstractions.Payments;
using TaxVision.PaymentApp.Domain.SaaSPayments;
using TaxVision.PaymentApp.Domain.ValueObjects;
using CheckoutSession = Stripe.Checkout.Session;
using CheckoutSessionCreateOptions = Stripe.Checkout.SessionCreateOptions;
using CheckoutSessionCustomerUpdateOptions = Stripe.Checkout.SessionCustomerUpdateOptions;
using CheckoutSessionGetOptions = Stripe.Checkout.SessionGetOptions;
using CheckoutSessionLineItemOptions = Stripe.Checkout.SessionLineItemOptions;
using CheckoutSessionLineItemPriceDataOptions = Stripe.Checkout.SessionLineItemPriceDataOptions;
using CheckoutSessionLineItemPriceDataProductDataOptions = Stripe.Checkout.SessionLineItemPriceDataProductDataOptions;
using CheckoutSessionPaymentIntentDataOptions = Stripe.Checkout.SessionPaymentIntentDataOptions;
// Alias explícito: este archivo vive en el namespace ...Providers.Stripe, así que una
// referencia calificada "Stripe.Checkout.X" se resuelve como relativa al namespace propio
// (…Providers.Stripe.Checkout, inexistente) en vez del namespace global del SDK.
using CheckoutSessionService = Stripe.Checkout.SessionService;

namespace TaxVision.PaymentApp.Infrastructure.Providers.Stripe;

/// <summary>
/// Provider primario. Usa <c>Stripe.net</c> contra <see cref="PaymentIntentService"/> /
/// <see cref="CustomerService"/> / <see cref="RefundService"/>. Zero throw hacia el caller:
/// toda <see cref="StripeException"/> se envuelve en <see cref="Result{T}"/>.
/// </summary>
[PaymentProvider(PaymentProviderCode.Stripe)]
public sealed class StripePaymentAdapter : IPaymentProvider, IProviderCustomerDeletion
{
    private readonly StripeClient _client;
    private readonly ILogger<StripePaymentAdapter> _logger;
    private readonly IPaymentAppMetrics _metrics;

    public StripePaymentAdapter(
        IOptions<StripeOptions> options,
        ILogger<StripePaymentAdapter> logger,
        IPaymentAppMetrics metrics
    )
        : this(new StripeClient(options.Value.SecretKey), logger, metrics) { }

    // Para pruebas: un StripeClient con HttpClient falso.
    internal StripePaymentAdapter(StripeClient client, ILogger<StripePaymentAdapter> logger, IPaymentAppMetrics metrics)
    {
        _client = client;
        _logger = logger;
        _metrics = metrics;
    }

    public PaymentProviderCode Code => PaymentProviderCode.Stripe;
    public ProviderCapabilities Capabilities => StripeCapabilities.Instance;

    public async Task<Result<ProviderCustomerToken>> GetOrCreateCustomerAsync(
        Guid tenantId,
        string email,
        string? name,
        CancellationToken ct
    )
    {
        var service = new CustomerService(_client);
        try
        {
            var search = await service.SearchAsync(
                new CustomerSearchOptions { Query = $"metadata['tenantId']:'{tenantId:N}'", Limit = 1 },
                cancellationToken: ct
            );

            var existing = search.Data.Count > 0 ? search.Data[0] : null;
            if (existing is not null)
                return Result.Success(new ProviderCustomerToken(existing.Id, PaymentProviderCode.Stripe));

            var created = await service.CreateAsync(
                new CustomerCreateOptions
                {
                    Email = email,
                    Name = name,
                    Metadata = new Dictionary<string, string> { ["tenantId"] = tenantId.ToString("N") },
                },
                cancellationToken: ct
            );

            return Result.Success(new ProviderCustomerToken(created.Id, PaymentProviderCode.Stripe));
        }
        catch (StripeException ex)
        {
            _logger.LogWarning(ex, "Stripe GetOrCreateCustomer failed for tenant {TenantId}", tenantId);
            return Result.Failure<ProviderCustomerToken>(
                new Error("Stripe.Customer.Failed", ex.StripeError?.Message ?? ex.Message)
            );
        }
    }

    public async Task<Result<SetupIntentInfo>> CreateSetupIntentAsync(
        ProviderCustomerToken customer,
        CancellationToken ct
    )
    {
        var service = new SetupIntentService(_client);
        try
        {
            var intent = await service.CreateAsync(
                new SetupIntentCreateOptions
                {
                    Customer = customer.Token,
                    PaymentMethodTypes = ["card"],
                    // La tarjeta se usará para cobros automáticos posteriores (renovaciones/cambios de plan).
                    Usage = "off_session",
                },
                cancellationToken: ct
            );

            return Result.Success(new SetupIntentInfo(intent.ClientSecret));
        }
        catch (StripeException ex)
        {
            _logger.LogWarning(ex, "Stripe CreateSetupIntent failed for customer {Customer}", customer.Token);
            return Result.Failure<SetupIntentInfo>(
                new Error("Stripe.SetupIntent.Failed", ex.StripeError?.Message ?? ex.Message)
            );
        }
    }

    public async Task<Result<SavedPaymentMethodInfo>> AttachPaymentMethodAsync(
        ProviderCustomerToken customer,
        string paymentMethodReference,
        CancellationToken ct
    )
    {
        var service = new PaymentMethodService(_client);
        try
        {
            var method = await service.AttachAsync(
                paymentMethodReference,
                new PaymentMethodAttachOptions { Customer = customer.Token },
                cancellationToken: ct
            );

            if (method.Card is null)
                return Result.Failure<SavedPaymentMethodInfo>(
                    new Error("Stripe.PaymentMethod.NotACard", "Only card payment methods are supported.")
                );

            return Result.Success(
                new SavedPaymentMethodInfo(
                    MethodReference: method.Id,
                    Brand: method.Card.Brand,
                    Last4: method.Card.Last4,
                    ExpMonth: (int)method.Card.ExpMonth,
                    ExpYear: (int)method.Card.ExpYear
                )
            );
        }
        catch (StripeException ex)
        {
            _logger.LogWarning(ex, "Stripe AttachPaymentMethod failed. Reference={Reference}", paymentMethodReference);
            return Result.Failure<SavedPaymentMethodInfo>(
                new Error("Stripe.PaymentMethod.AttachFailed", ex.StripeError?.Message ?? ex.Message)
            );
        }
    }

    public async Task<Result> DetachPaymentMethodAsync(string paymentMethodReference, CancellationToken ct)
    {
        var service = new PaymentMethodService(_client);
        try
        {
            await service.DetachAsync(paymentMethodReference, cancellationToken: ct);
            return Result.Success();
        }
        catch (StripeException ex)
        {
            _logger.LogWarning(ex, "Stripe DetachPaymentMethod failed. Reference={Reference}", paymentMethodReference);
            return Result.Failure(
                new Error("Stripe.PaymentMethod.DetachFailed", ex.StripeError?.Message ?? ex.Message)
            );
        }
    }

    /// <summary>CP-06: borra el customer; Stripe desvincula con él sus métodos y conserva el historial de cobros.</summary>
    public async Task<Result> DeleteCustomerAsync(string customerReference, CancellationToken ct)
    {
        try
        {
            await new CustomerService(_client).DeleteAsync(customerReference, cancellationToken: ct);
            return Result.Success();
        }
        catch (StripeException ex) when (ex.HttpStatusCode == HttpStatusCode.NotFound)
        {
            return Result.Success();
        }
        catch (StripeException ex)
        {
            _logger.LogWarning(ex, "Stripe DeleteCustomer failed. Reference={Reference}", customerReference);
            return Result.Failure(new Error("Stripe.Customer.DeleteFailed", ex.StripeError?.Message ?? ex.Message));
        }
    }

    public async Task<Result<ChargeAuthorizationResult>> AuthorizeChargeAsync(
        ChargeAuthorizationRequest request,
        CancellationToken ct
    )
    {
        var service = new PaymentIntentService(_client);
        var hasPaymentMethod = request.SpecificPaymentMethod is not null;
        var stopwatch = Stopwatch.StartNew();

        try
        {
            var intent = await service.CreateAsync(
                new PaymentIntentCreateOptions
                {
                    Amount = request.Amount.AmountCents,
                    Currency = request.Amount.Currency.ToLowerInvariant(),
                    Customer = request.Customer.Token,
                    PaymentMethod = request.SpecificPaymentMethod?.Token,
                    PaymentMethodTypes = hasPaymentMethod ? ["card"] : null,
                    Confirm = hasPaymentMethod,
                    OffSession = hasPaymentMethod,
                    // Stripe rechaza StatementDescriptor para payment_method_type "card" —
                    // pide StatementDescriptorSuffix en su lugar (se concatena al descriptor
                    // ya configurado en el dashboard de la cuenta Stripe).
                    StatementDescriptorSuffix = request.Descriptor.Value,
                    Metadata = request.Metadata.ToDictionary(kv => kv.Key, kv => kv.Value),
                },
                new RequestOptions { IdempotencyKey = request.IdempotencyKey.Value },
                ct
            );

            return Result.Success(MapToChargeResult(intent));
        }
        catch (StripeException ex)
        {
            _logger.LogWarning(
                ex,
                "Stripe AuthorizeCharge failed. IdempotencyKey={IdempotencyKey}",
                request.IdempotencyKey.Value
            );
            return Result.Success(
                new ChargeAuthorizationResult(
                    ProviderChargeReference: ex.StripeError?.PaymentIntent?.Id ?? string.Empty,
                    Status: PaymentStatus.Failed,
                    FailureCode: ex.StripeError?.Code,
                    FailureMessage: ex.StripeError?.Message ?? ex.Message,
                    OutcomeUnknown: StripeChargeFailure.IsOutcomeUnknown(ex)
                )
            );
        }
        finally
        {
            _metrics.RecordProviderLatency(
                stopwatch.Elapsed.TotalMilliseconds,
                PaymentProviderCode.Stripe.ToString(),
                nameof(AuthorizeChargeAsync)
            );
        }
    }

    private static ChargeAuthorizationResult MapToChargeResult(PaymentIntent intent) =>
        intent.Status switch
        {
            "succeeded" => new ChargeAuthorizationResult(intent.Id, PaymentStatus.Succeeded),
            "requires_action" or "requires_source_action" => new ChargeAuthorizationResult(
                intent.Id,
                PaymentStatus.RequiresAction,
                NextActionType: intent.NextAction?.Type,
                NextActionUrl: intent.NextAction?.RedirectToUrl?.Url
            ),
            "processing" => new ChargeAuthorizationResult(intent.Id, PaymentStatus.Processing),
            _ => new ChargeAuthorizationResult(
                intent.Id,
                PaymentStatus.Failed,
                FailureCode: intent.Status,
                FailureMessage: intent.LastPaymentError?.Message
            ),
        };

    public async Task<Result<ChargeAuthorizationResult>> GetChargeStatusAsync(
        string providerChargeReference,
        CancellationToken ct
    )
    {
        // Bug real encontrado en la verificación E2E de PayFlow: para un checkout de onboarding
        // cuya referencia cayó al fallback documentado en CreateHostedCheckoutSessionAsync (id de
        // Checkout Session, prefijo "cs_", en vez de PaymentIntent, prefijo "pi_"), resolverla
        // contra el PaymentIntentService de abajo siempre devolvía 404 "No such payment_intent" --
        // PendingChargeReconciliationJob nunca podía reconciliar estos pagos y quedaban
        // Processing para siempre. Los prefijos de id de Stripe son estables y públicos (parte de
        // su API), así que discriminar por ellos acá es seguro.
        if (providerChargeReference.StartsWith("cs_", StringComparison.Ordinal))
            return await GetCheckoutSessionStatusAsync(providerChargeReference, ct);

        var service = new PaymentIntentService(_client);
        try
        {
            var intent = await service.GetAsync(providerChargeReference, cancellationToken: ct);
            return Result.Success(MapToChargeResult(intent));
        }
        catch (StripeException ex)
        {
            _logger.LogWarning(ex, "Stripe GetChargeStatus failed. Reference={Reference}", providerChargeReference);
            return Result.Failure<ChargeAuthorizationResult>(
                new Error("Stripe.ChargeStatus.Failed", ex.StripeError?.Message ?? ex.Message)
            );
        }
    }

    /// <summary>Search tarda hasta un minuto en ver un cargo nuevo: la reconciliación llega mucho después. Cada
    /// reintento del dunning deja su propio PaymentIntent con la misma metadata.</summary>
    public async Task<Result<ChargeLookup>> FindChargeAsync(
        Guid saaSPaymentId,
        DateTime createdAfterUtc,
        CancellationToken ct
    )
    {
        var service = new PaymentIntentService(_client);
        try
        {
            var found = await service.SearchAsync(
                new PaymentIntentSearchOptions { Query = $"metadata['saaSPaymentId']:'{saaSPaymentId:N}'" },
                cancellationToken: ct
            );
            var intents = found.Data.OrderByDescending(intent => intent.Created).ToList();
            var charge =
                intents.FirstOrDefault(intent => intent.Status == "succeeded")
                ?? intents.FirstOrDefault(intent => intent.Created >= createdAfterUtc);

            return Result.Success(
                charge is null
                    ? new ChargeLookup(ChargeLookupOutcome.NotFound)
                    : new ChargeLookup(ChargeLookupOutcome.Found, MapToChargeResult(charge))
            );
        }
        catch (StripeException ex)
        {
            _logger.LogWarning(ex, "Stripe charge search failed for SaaSPayment {SaaSPaymentId}.", saaSPaymentId);
            return Result.Failure<ChargeLookup>(
                new Error("Stripe.ChargeSearch.Failed", ex.StripeError?.Message ?? ex.Message)
            );
        }
    }

    private async Task<Result<ChargeAuthorizationResult>> GetCheckoutSessionStatusAsync(
        string sessionId,
        CancellationToken ct
    )
    {
        var service = new CheckoutSessionService(_client);
        try
        {
            var session = await service.GetAsync(
                sessionId,
                new CheckoutSessionGetOptions { Expand = ["payment_intent"] },
                cancellationToken: ct
            );

            // Reconciliar hacia el PaymentIntent real en cuanto exista -- mismo criterio que el
            // webhook checkout.session.completed (ParseCheckoutSessionCompleted): así refund/dispute
            // futuros, que llegan referenciando el PaymentIntent y no la Session, pueden resolver
            // este pago.
            var reference = string.IsNullOrEmpty(session.PaymentIntentId) ? session.Id : session.PaymentIntentId;

            return Result.Success(
                session.PaymentStatus switch
                {
                    "paid" or "no_payment_required" => new ChargeAuthorizationResult(
                        reference,
                        PaymentStatus.Succeeded
                    ),
                    _ when session.Status == "expired" => new ChargeAuthorizationResult(
                        reference,
                        PaymentStatus.Failed,
                        FailureCode: "Stripe.CheckoutSession.Expired",
                        FailureMessage: "The checkout session expired before payment was completed."
                    ),
                    _ => new ChargeAuthorizationResult(reference, PaymentStatus.Processing),
                }
            );
        }
        catch (StripeException ex)
        {
            _logger.LogWarning(ex, "Stripe GetCheckoutSessionStatus failed. SessionId={SessionId}", sessionId);
            return Result.Failure<ChargeAuthorizationResult>(
                new Error("Stripe.ChargeStatus.Failed", ex.StripeError?.Message ?? ex.Message)
            );
        }
    }

    public Task<Result<ChargeAuthorizationResult>> FinalizeHostedCheckoutAsync(
        string providerChargeReference,
        Money amount,
        CancellationToken ct
    ) => GetChargeStatusAsync(providerChargeReference, ct);

    public async Task<Result<CaptureResult>> CaptureAsync(
        string providerChargeReference,
        Money amount,
        CancellationToken ct
    )
    {
        var service = new PaymentIntentService(_client);
        try
        {
            var intent = await service.CaptureAsync(
                providerChargeReference,
                new PaymentIntentCaptureOptions { AmountToCapture = amount.AmountCents },
                cancellationToken: ct
            );

            var status = intent.Status == "succeeded" ? PaymentStatus.Succeeded : PaymentStatus.Processing;
            return Result.Success(new CaptureResult(intent.Id, status, amount));
        }
        catch (StripeException ex)
        {
            _logger.LogWarning(ex, "Stripe Capture failed. Reference={Reference}", providerChargeReference);
            return Result.Failure<CaptureResult>(
                new Error("Stripe.Capture.Failed", ex.StripeError?.Message ?? ex.Message)
            );
        }
    }

    public async Task<Result<RefundResult>> RefundAsync(
        string providerChargeReference,
        Money amount,
        string reason,
        string idempotencyKey,
        CancellationToken ct
    )
    {
        var service = new RefundService(_client);
        var stopwatch = Stopwatch.StartNew();
        try
        {
            var refund = await service.CreateAsync(
                new RefundCreateOptions
                {
                    PaymentIntent = providerChargeReference,
                    Amount = amount.AmountCents,
                    Metadata = new Dictionary<string, string> { ["reason"] = reason },
                },
                new RequestOptions { IdempotencyKey = idempotencyKey },
                ct
            );

            var status = refund.Status == "succeeded" ? PaymentStatus.Refunded : PaymentStatus.Processing;
            return Result.Success(new RefundResult(refund.Id, status, amount));
        }
        catch (StripeException ex)
        {
            _logger.LogWarning(ex, "Stripe Refund failed. Reference={Reference}", providerChargeReference);
            // 5xx, sin respuesta o 429: se reintenta con la misma clave; un 4xx es rechazo.
            var transient =
                StripeChargeFailure.IsOutcomeUnknown(ex) || ex.HttpStatusCode == HttpStatusCode.TooManyRequests;
            return Result.Failure<RefundResult>(
                new Error(
                    transient ? "Stripe.Refund.Unavailable" : "Stripe.Refund.Failed",
                    ex.StripeError?.Message ?? ex.Message
                )
            );
        }
        finally
        {
            _metrics.RecordProviderLatency(
                stopwatch.Elapsed.TotalMilliseconds,
                PaymentProviderCode.Stripe.ToString(),
                nameof(RefundAsync)
            );
        }
    }

    /// <summary>PayFlow (Fase 8) — Checkout Session en modo <c>payment</c>. Investigado a fondo en
    /// la verificación E2E: Stripe documenta <c>payment_intent</c> como <c>nullable</c> en la
    /// respuesta de creación (no se garantiza sincrónico, ni con <c>Expand</c> — si el campo crudo
    /// viene null no hay nada que expandir). Cuando eso pasa, usamos el propio id de la Session
    /// como referencia provisoria; el webhook <c>checkout.session.completed</c>
    /// (<see cref="ParseWebhookEventAsync"/>) confirma el pago y reconcilia la referencia real.</summary>
    public async Task<Result<HostedCheckoutSessionResult>> CreateHostedCheckoutSessionAsync(
        HostedCheckoutSessionRequest request,
        CancellationToken ct
    )
    {
        var service = new CheckoutSessionService(_client);
        try
        {
            // Auto-renewal: cuando el caller pide guardar el método, se adjunta un Customer y se
            // marca SetupFutureUsage=off_session para que Stripe deje la tarjeta chargeable sin
            // interacción. En ese modo Stripe exige Customer (no CustomerEmail) y CustomerUpdate
            // para aceptar los datos que Checkout recopila del comprador.
            var useOffSessionSetup =
                request.StoreMethodForOffSession && !string.IsNullOrEmpty(request.ProviderCustomerId);
            // Alta: la oficina no existe todavía, así que Stripe crea el Customer en este mismo checkout.
            var createsCustomer = request.StoreMethodForOffSession && !useOffSessionSetup;

            var paymentIntentData = new CheckoutSessionPaymentIntentDataOptions
            {
                StatementDescriptorSuffix = request.Descriptor.Value,
                Metadata = request.Metadata.ToDictionary(kv => kv.Key, kv => kv.Value),
            };
            if (useOffSessionSetup || createsCustomer)
                paymentIntentData.SetupFutureUsage = "off_session";

            var options = new CheckoutSessionCreateOptions
            {
                Mode = "payment",
                PaymentMethodTypes = ToStripeCheckoutPaymentMethodTypes(request.Method),
                LineItems =
                [
                    new CheckoutSessionLineItemOptions
                    {
                        Quantity = 1,
                        PriceData = new CheckoutSessionLineItemPriceDataOptions
                        {
                            Currency = request.Amount.Currency.ToLowerInvariant(),
                            UnitAmount = request.Amount.AmountCents,
                            ProductData = new CheckoutSessionLineItemPriceDataProductDataOptions
                            {
                                Name = request.Descriptor.Value,
                            },
                        },
                    },
                ],
                SuccessUrl = request.SuccessUrl,
                CancelUrl = request.CancelUrl,
                ExpiresAt = request.ExpiresAtUtc,
                PaymentIntentData = paymentIntentData,
                Metadata = request.Metadata.ToDictionary(kv => kv.Key, kv => kv.Value),
                // Expand no fuerza la creación sincrónica del PaymentIntent -- sólo trae el
                // objeto completo SI el campo crudo ya viene poblado. Se deja porque a veces sí
                // ayuda (no hace daño) pero el fallback de abajo es lo que hace el flujo
                // confiable de verdad.
                Expand = ["payment_intent"],
            };

            if (useOffSessionSetup)
            {
                options.Customer = request.ProviderCustomerId;
                options.CustomerUpdate = new CheckoutSessionCustomerUpdateOptions { Address = "auto" };
            }
            else
            {
                options.CustomerEmail = request.PayerEmail;
                if (createsCustomer)
                    options.CustomerCreation = "always";
            }

            var session = await service.CreateAsync(
                options,
                new RequestOptions { IdempotencyKey = request.IdempotencyKey.Value },
                ct
            );

            // Fallback documentado: si Stripe no creó el PaymentIntent sincrónicamente, usamos el
            // id de la propia Session como referencia provisoria (siempre presente) -- el webhook
            // checkout.session.completed la reconcilia con el PaymentIntent real una vez que existe.
            var providerReference = string.IsNullOrEmpty(session.PaymentIntentId)
                ? session.Id
                : session.PaymentIntentId;

            return Result.Success(new HostedCheckoutSessionResult(session.Id, providerReference, session.Url));
        }
        catch (StripeException ex)
        {
            _logger.LogWarning(
                ex,
                "Stripe CreateHostedCheckoutSession failed. IdempotencyKey={IdempotencyKey}",
                request.IdempotencyKey.Value
            );
            return Result.Failure<HostedCheckoutSessionResult>(
                new Error("Stripe.CheckoutSession.Failed", ex.StripeError?.Message ?? ex.Message)
            );
        }
    }

    private static List<string> ToStripeCheckoutPaymentMethodTypes(PaymentMethodKind method) =>
        method switch
        {
            PaymentMethodKind.Card or PaymentMethodKind.ApplePay or PaymentMethodKind.GooglePay => ["card"],
            PaymentMethodKind.AchDebit => ["us_bank_account"],
            PaymentMethodKind.SepaDebit => ["sepa_debit"],
            _ => ["card"],
        };

    public Task<Result<WebhookVerificationResult>> VerifyWebhookSignatureAsync(
        ProviderWebhookVerificationRequest request,
        CancellationToken ct
    )
    {
        if (string.IsNullOrWhiteSpace(request.SigningSecret))
            return Task.FromResult(
                Result.Failure<WebhookVerificationResult>(
                    new Error("Stripe.WebhookSecret.Missing", "Stripe webhook secret is not configured.")
                )
            );

        var signatureHeader = request.Headers.TryGetValue("Stripe-Signature", out var value) ? value : string.Empty;

        try
        {
            // Bug real encontrado en la verificación E2E de PayFlow: Stripe.net 47.4.0 tiene
            // hardcodeada la API version que espera (2025-02-24.acacia) y por default
            // ConstructEvent tira excepción si la cuenta usa una más nueva -- Stripe mismo
            // recomienda este flag en el mensaje de la excepción. El chequeo de versión no tiene
            // nada que ver con la autenticidad del webhook: la validación HMAC de la firma (lo
            // único que realmente garantiza que el payload vino de Stripe) se sigue haciendo
            // igual con este flag en false.
            var stripeEvent = EventUtility.ConstructEvent(
                request.RawPayload,
                signatureHeader,
                request.SigningSecret,
                throwOnApiVersionMismatch: false
            );
            return Task.FromResult(
                Result.Success(new WebhookVerificationResult(stripeEvent.Id, stripeEvent.Type, request.RawPayload))
            );
        }
        catch (StripeException ex)
        {
            _logger.LogWarning(ex, "Stripe webhook signature verification failed.");
            // F3: no se ecoa ex.Message al caller (endpoint anónimo) — el detalle queda solo en el log.
            return Task.FromResult(
                Result.Failure<WebhookVerificationResult>(
                    new Error("Stripe.WebhookSignature.Invalid", "The webhook signature could not be verified.")
                )
            );
        }
    }

    public Task<Result<WebhookEventPayload>> ParseWebhookEventAsync(
        string rawPayload,
        string eventType,
        CancellationToken ct
    )
    {
        Event stripeEvent;
        try
        {
            // Mismo mismatch de versión de API que en VerifyWebhookSignatureAsync -- ParseEvent
            // tiene el mismo chequeo por default.
            stripeEvent = EventUtility.ParseEvent(rawPayload, throwOnApiVersionMismatch: false);
        }
        catch (Exception ex) when (ex is StripeException or System.Text.Json.JsonException)
        {
            _logger.LogWarning(ex, "Stripe webhook payload could not be parsed.");
            return Task.FromResult(
                Result.Failure<WebhookEventPayload>(new Error("Stripe.Webhook.ParseFailed", ex.Message))
            );
        }

        var result = eventType switch
        {
            "payment_intent.succeeded" => ParsePaymentIntent(stripeEvent, PaymentStatus.Succeeded),
            "payment_intent.payment_failed" => ParsePaymentIntent(stripeEvent, PaymentStatus.Failed),
            "payment_intent.canceled" => ParsePaymentIntent(stripeEvent, PaymentStatus.Cancelled),
            "checkout.session.completed" => ParseCheckoutSessionCompleted(stripeEvent),
            "checkout.session.expired" => ParseCheckoutSessionExpired(stripeEvent),
            "charge.refunded" => ParseCharge(stripeEvent),
            "charge.dispute.created" => ParseDispute(stripeEvent),
            "charge.dispute.closed" => ParseDisputeClosed(stripeEvent),
            _ => Result.Failure<WebhookEventPayload>(
                new Error("Stripe.Webhook.UnsupportedEventType", $"Event type '{eventType}' is not handled.")
            ),
        };

        // P29: la fecha del evento en Stripe es la fecha de negocio, no la de procesamiento.
        if (result.IsSuccess)
            result = Result.Success(
                result.Value with
                {
                    ProviderOccurredAtUtc = DateTime.SpecifyKind(stripeEvent.Created, DateTimeKind.Utc),
                }
            );

        return Task.FromResult(result);
    }

    /// <summary>PayFlow — la contraparte del fallback en <see cref="CreateHostedCheckoutSessionAsync"/>:
    /// resuelve el <c>SaaSPayment</c> por el id de Session (guardado como referencia provisoria si
    /// el PaymentIntent no estaba disponible al crearla) y, si para este punto Stripe ya tiene un
    /// PaymentIntent real asociado, lo trae en <see cref="WebhookEventPayload.ReconciledChargeReference"/>
    /// para que el handler lo persista -- así refund/dispute (que llegan referenciando el
    /// PaymentIntent/charge, no la Session) puedan seguir resolviendo este pago después.</summary>
    private static Result<WebhookEventPayload> ParseCheckoutSessionCompleted(Event stripeEvent)
    {
        if (stripeEvent.Data.Object is not CheckoutSession session)
            return Result.Failure<WebhookEventPayload>(
                new Error("Stripe.Webhook.UnexpectedPayload", "Expected a Checkout Session object.")
            );

        var status = session.PaymentStatus switch
        {
            "paid" or "no_payment_required" => PaymentStatus.Succeeded,
            _ => PaymentStatus.Failed,
        };

        return Result.Success(
            new WebhookEventPayload(
                ProviderChargeReference: session.Id,
                Status: status,
                FailureCode: status == PaymentStatus.Failed ? "Stripe.CheckoutSession.Unpaid" : null,
                FailureMessage: status == PaymentStatus.Failed ? "Checkout session completed without payment." : null,
                RefundedAmountCents: null,
                ReconciledChargeReference: string.IsNullOrEmpty(session.PaymentIntentId)
                    ? null
                    : session.PaymentIntentId,
                PaidAmountCents: status == PaymentStatus.Succeeded ? session.AmountTotal : null,
                PaidCurrency: status == PaymentStatus.Succeeded ? session.Currency : null
            )
        );
    }

    /// <summary>Sesión de checkout que expiró sin pago (el comprador la abandonó, o su intento fue
    /// declinado y no reintentó antes del vencimiento). Se resuelve por el id de Session -- la
    /// referencia provisoria que guarda <see cref="CreateHostedCheckoutSessionAsync"/> cuando aún no
    /// hay PaymentIntent -- para que el pago del onboarding se marque Failed y el comprador reciba el
    /// aviso con link de reintento. Sin esto, un onboarding abandonado que nunca vuelve al front (por
    /// tanto sin reconcile) quedaba congelado en Processing y jamás se le notificaba.</summary>
    private static Result<WebhookEventPayload> ParseCheckoutSessionExpired(Event stripeEvent)
    {
        if (stripeEvent.Data.Object is not CheckoutSession session)
            return Result.Failure<WebhookEventPayload>(
                new Error("Stripe.Webhook.UnexpectedPayload", "Expected a Checkout Session object.")
            );

        return Result.Success(
            new WebhookEventPayload(
                ProviderChargeReference: session.Id,
                Status: PaymentStatus.Failed,
                FailureCode: "Stripe.CheckoutSession.Expired",
                FailureMessage: "The checkout session expired before payment was completed.",
                RefundedAmountCents: null
            )
        );
    }

    private static Result<WebhookEventPayload> ParsePaymentIntent(Event stripeEvent, PaymentStatus mappedStatus)
    {
        if (stripeEvent.Data.Object is not PaymentIntent intent)
            return Result.Failure<WebhookEventPayload>(
                new Error("Stripe.Webhook.UnexpectedPayload", "Expected a PaymentIntent object.")
            );

        return Result.Success(
            new WebhookEventPayload(
                ProviderChargeReference: intent.Id,
                Status: mappedStatus,
                FailureCode: intent.LastPaymentError?.Code,
                FailureMessage: intent.LastPaymentError?.Message,
                RefundedAmountCents: null,
                // Monto cobrado autoritativo solo en el éxito — el handler lo coteja con el cargo (F2).
                PaidAmountCents: mappedStatus == PaymentStatus.Succeeded ? intent.Amount : null,
                PaidCurrency: mappedStatus == PaymentStatus.Succeeded ? intent.Currency : null
            )
        );
    }

    private static Result<WebhookEventPayload> ParseCharge(Event stripeEvent)
    {
        if (stripeEvent.Data.Object is not Charge charge)
            return Result.Failure<WebhookEventPayload>(
                new Error("Stripe.Webhook.UnexpectedPayload", "Expected a Charge object.")
            );

        return Result.Success(
            new WebhookEventPayload(
                ProviderChargeReference: charge.PaymentIntentId ?? charge.Id,
                Status: PaymentStatus.Refunded,
                FailureCode: null,
                FailureMessage: null,
                RefundedAmountCents: charge.AmountRefunded
            )
        );
    }

    private static Result<WebhookEventPayload> ParseDispute(Event stripeEvent)
    {
        if (stripeEvent.Data.Object is not Dispute dispute)
            return Result.Failure<WebhookEventPayload>(
                new Error("Stripe.Webhook.UnexpectedPayload", "Expected a Dispute object.")
            );

        return Result.Success(
            new WebhookEventPayload(
                ProviderChargeReference: dispute.PaymentIntentId ?? string.Empty,
                Status: PaymentStatus.ChargedBack,
                FailureCode: dispute.Reason,
                FailureMessage: "Chargeback dispute created.",
                RefundedAmountCents: null
            )
        );
    }

    // Cierre de la disputa: "won" y "warning_closed" (consulta cerrada sin contracargo) devuelven los fondos.
    private static Result<WebhookEventPayload> ParseDisputeClosed(Event stripeEvent)
    {
        if (stripeEvent.Data.Object is not Dispute dispute)
            return Result.Failure<WebhookEventPayload>(
                new Error("Stripe.Webhook.UnexpectedPayload", "Expected a Dispute object.")
            );

        ChargebackOutcome? outcome = dispute.Status switch
        {
            "won" or "warning_closed" => ChargebackOutcome.Won,
            "lost" => ChargebackOutcome.Lost,
            _ => null,
        };
        if (outcome is null)
            return Result.Failure<WebhookEventPayload>(
                new Error("Stripe.Webhook.UnsupportedDisputeStatus", $"Dispute status '{dispute.Status}' is not final.")
            );

        return Result.Success(
            new WebhookEventPayload(
                ProviderChargeReference: dispute.PaymentIntentId ?? string.Empty,
                Status: PaymentStatus.ChargedBack,
                FailureCode: dispute.Reason,
                FailureMessage: $"Chargeback dispute {dispute.Status}.",
                RefundedAmountCents: null,
                DisputeOutcome: outcome
            )
        );
    }
}
