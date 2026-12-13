using BuildingBlocks.Messaging;
using BuildingBlocks.Persistence;
using Microsoft.Extensions.Logging;
using TaxVision.PaymentApp.Application.Abstractions;
using TaxVision.PaymentApp.Domain.ProviderCustomers;
using TaxVision.PaymentApp.Domain.ValueObjects;

namespace TaxVision.PaymentApp.Application.Onboarding.Commands;

/// <summary>Deja la tarjeta con que se pagó el alta como tarjeta de renovación de la oficina recién creada.
/// Lo publica <c>OnboardingPaymentRehomeConsumer</c>; va a la cola durable <c>payment-app-provider-calls</c>.</summary>
public sealed record SaveOnboardingCardCommand(Guid TenantId, Guid SaaSPaymentId, string CheckoutSessionId);

public static class SaveOnboardingCardHandler
{
    public static async Task Handle(
        SaveOnboardingCardCommand command,
        IStripeCheckoutCardReader cards,
        ITenantProviderCustomerRepository customers,
        IUnitOfWork unitOfWork,
        ILogger<TenantProviderCustomer> logger,
        CancellationToken ct
    )
    {
        var read = await cards.ReadAsync(command.CheckoutSessionId, ct);
        if (read.IsFailure)
            throw new DependencyNotReadyException("StripeCheckoutSession", read.Error.Code);
        if (read.Value is not { } card)
            return; // Renovación manual o método que no es tarjeta: no hay nada que guardar.

        // Si la oficina ya tiene una tarjeta, manda la suya.
        var customer = await customers.GetByTenantAndProviderAsync(command.TenantId, PaymentProviderCode.Stripe, ct);
        if (customer is not null)
            return;

        var nowUtc = DateTime.UtcNow;
        var reference = ProviderCustomerReference.Create(PaymentProviderCode.Stripe, card.StripeCustomerId);
        if (reference.IsFailure)
        {
            LogRejected(logger, command, reference.Error.Code);
            return;
        }

        var registered = TenantProviderCustomer.Register(
            command.TenantId,
            PaymentProviderCode.Stripe,
            reference.Value,
            card.PayerEmail,
            nowUtc
        );
        if (registered.IsFailure)
        {
            LogRejected(logger, command, registered.Error.Code);
            return;
        }

        var attached = registered.Value.AttachPaymentMethod(
            card.MethodReference,
            card.Brand,
            card.Last4,
            card.ExpMonth,
            card.ExpYear,
            setAsDefault: true,
            nowUtc
        );
        if (attached.IsFailure)
        {
            LogRejected(logger, command, attached.Error.Code);
            return;
        }

        await customers.AddAsync(registered.Value, ct);
        await unitOfWork.SaveChangesAsync(ct);
        logger.LogInformation(
            "Signup card saved for renewals of tenant {TenantId} (payment {PaymentId}).",
            command.TenantId,
            command.SaaSPaymentId
        );
    }

    private static void LogRejected(ILogger logger, SaveOnboardingCardCommand command, string code) =>
        logger.LogWarning(
            "Signup card of payment {PaymentId} could not be saved for tenant {TenantId}: {Code}.",
            command.SaaSPaymentId,
            command.TenantId,
            code
        );
}
