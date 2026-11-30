using BuildingBlocks.Common;
using BuildingBlocks.Persistence;
using BuildingBlocks.Platform;
using BuildingBlocks.PurchaseIntentAmount;
using BuildingBlocks.Results;
using Microsoft.Extensions.Logging;
using TaxVision.PaymentApp.Application.Abstractions;
using TaxVision.PaymentApp.Application.Abstractions.Payments;
using TaxVision.PaymentApp.Application.Common;
using TaxVision.PaymentApp.Application.Common.Branding;
using TaxVision.PaymentApp.Application.Common.HostedCheckout;
using TaxVision.PaymentApp.Application.SaaSPayments.Common;
using TaxVision.PaymentApp.Domain.SaaSPayments;
using TaxVision.PaymentApp.Domain.ValueObjects;

namespace TaxVision.PaymentApp.Application.AddOnCheckouts.Commands;

/// <summary>
/// Crea la sesión de checkout hosteada para comprar un add-on. Los pasos comunes los pone
/// <see cref="HostedCheckoutPipeline"/>; acá solo vive lo propio del add-on. El webhook (source of truth)
/// confirma el pago y publica el evento que Subscription consume para activarlo.
/// </summary>
public static class CreateAddOnCheckoutHandler
{
    public static async Task<Result<AddOnCheckoutResponse>> Handle(
        CreateAddOnCheckoutCommand command,
        ISaaSPaymentRepository payments,
        IPaymentAdapterFactory providerFactory,
        IPaymentAuditLogWriter audit,
        IUnitOfWork unitOfWork,
        IPaymentAppMetrics metrics,
        ICorrelationContext correlation,
        IPurchaseIntentAmountVerifier intentVerifier,
        ILogger<SaaSPayment> logger,
        IPlatformSettings platform,
        ICheckoutReturnUrlGuard returnUrls,
        IOnboardingPaymentMethodCatalog paymentMethods,
        CancellationToken ct
    )
    {
        // SEC-M1.C: ver CreateSeatsCheckoutHandler — firma HMAC local, fail-closed sólo en mismatch.
        var verify = intentVerifier.Verify(
            new PurchaseIntentAmountInput(
                command.TenantId,
                PurchaseIntentKind.AddOn,
                command.AddOnPurchaseIntentId,
                command.AmountCents,
                command.Currency
            ),
            command.AmountSignature
        );
        if (verify.IsFailure)
            return Result.Failure<AddOnCheckoutResponse>(verify.Error);

        var method = await CheckoutPaymentMethodGuard.EnsureAvailableAsync(
            paymentMethods,
            command.Provider,
            command.Method,
            ct
        );
        if (method.IsFailure)
            return Result.Failure<AddOnCheckoutResponse>(method.Error);

        var request = new HostedCheckoutRequest(
            command.IdempotencyKey,
            command.PayerEmail,
            command.SuccessUrl,
            command.CancelUrl,
            command.Provider,
            command.Method
        );

        var result = await HostedCheckoutPipeline.RunAsync(
            request,
            PolicyFor(command, platform.Current),
            payments,
            providerFactory,
            audit,
            unitOfWork,
            metrics,
            correlation,
            logger,
            returnUrls,
            ct
        );

        return result.IsFailure
            ? Result.Failure<AddOnCheckoutResponse>(result.Error)
            : Result.Success(
                new AddOnCheckoutResponse(
                    result.Value.PaymentId,
                    result.Value.CheckoutUrl,
                    result.Value.ProviderSessionId,
                    result.Value.ExpiresAtUtc
                )
            );
    }

    private static HostedCheckoutPolicy PolicyFor(
        CreateAddOnCheckoutCommand command,
        PlatformSettingsSnapshot platform
    ) =>
        new()
        {
            PaymentType = SaaSPaymentType.AddOnPurchaseCharge,
            Subject = "Add-on checkout",
            ReferenceId = command.AddOnPurchaseIntentId,
            StatementDescriptor = PlatformStatementDescriptors.For(platform, "ADDON"),
            // Subscription (dueño del catálogo y del prorrateo) ya resolvió el total.
            ResolveAmount = _ => Task.FromResult(Money.Create(command.AmountCents, command.Currency)),
            CreatePayment = (key, amount, descriptor, nowUtc) =>
                SaaSPayment
                    .Create(
                        command.TenantId,
                        key,
                        amount,
                        SaaSPaymentType.AddOnPurchaseCharge,
                        command.AddOnPurchaseIntentId,
                        command.Provider,
                        descriptor,
                        actorUserId: Guid.Empty,
                        nowUtc,
                        discountAmountCents: command.DiscountAmountCents,
                        discountSource: command.DiscountSource,
                        discountLabel: command.DiscountLabel,
                        discountTerms: command.DiscountTerms,
                        breakdown: ChargeBreakdowns.FromRequest(
                            command.Quantity,
                            command.UnitAmountCents,
                            amount.AmountCents
                        )
                    )
                    .WithConceptFor(SaaSPaymentType.AddOnPurchaseCharge, command.Quantity, command.AddOnDisplayName)
                    // PRC-03: nombre, ciclo y hasta cuándo cubre el prorrateo, para el recibo.
                    .WithLines(command.Lines),
            DecideOnExisting = DecideOnExisting,
            BuildMetadata = payment => new Dictionary<string, string>
            {
                ["tenantId"] = command.TenantId.ToString("N"),
                ["addOnPurchaseIntentId"] = command.AddOnPurchaseIntentId.ToString("N"),
                ["saaSPaymentId"] = payment.Id.ToString("N"),
            },
            BuildAuditPayload = (payment, session) =>
                new
                {
                    payment.Status,
                    AddOnPurchaseIntentId = command.AddOnPurchaseIntentId,
                    session.ProviderSessionId,
                },
        };

    // Clave única por intención (addon-checkout-{intentId}): un re-submit de la MISMA intención replaya su
    // sesión; una intención fallida se reintenta como una compra nueva, con su propia clave.
    private static Result<ExistingPaymentDecision> DecideOnExisting(SaaSPayment existing, DateTime nowUtc) =>
        HostedCheckoutPipeline.TryBuildResponse(existing) is { } replay
            ? Result.Success(ExistingPaymentDecision.Replay(replay))
            : Result.Failure<ExistingPaymentDecision>(
                new Error(
                    "AddOn.Checkout.NotReplayable",
                    "A checkout already exists for this request but has no usable session."
                )
            );
}
