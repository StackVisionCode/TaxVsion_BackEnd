using BuildingBlocks.Messaging;
using BuildingBlocks.Results;
using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.PaymentApp.Application.Abstractions;
using TaxVision.PaymentApp.Application.Onboarding.Commands;
using TaxVision.PaymentApp.Domain.ProviderCustomers;
using TaxVision.PaymentApp.Domain.ValueObjects;
using TaxVision.PaymentApp.Tests.TestDoubles;

namespace TaxVision.PaymentApp.Tests.Application;

/// <summary>La tarjeta con que se pagó el alta queda como tarjeta de renovación de la oficina nueva.</summary>
public sealed class SaveOnboardingCardHandlerTests
{
    private static readonly Guid TenantId = Guid.NewGuid();

    private static readonly StripePaymentMethodWebhookData Card = new(
        TenantId: null,
        StripeCustomerId: "cus_1",
        PayerEmail: "buyer@example.com",
        MethodReference: "pm_1",
        Brand: "visa",
        Last4: "4242",
        ExpMonth: 12,
        ExpYear: 2030
    );

    [Fact]
    public async Task Saves_the_signup_card_as_the_default_card_of_the_office()
    {
        var customers = new CustomerRepository();

        await HandleAsync(Result.Success<StripePaymentMethodWebhookData?>(Card), customers);

        Assert.Equal(TenantId, customers.Stored!.TenantId);
        Assert.Equal("cus_1", customers.Stored.CustomerReference.Value);
        Assert.Equal("4242", customers.Stored.GetDefaultMethod()!.Last4);
    }

    [Fact]
    public async Task A_redelivery_does_not_add_the_card_twice()
    {
        var customers = new CustomerRepository();

        await HandleAsync(Result.Success<StripePaymentMethodWebhookData?>(Card), customers);
        await HandleAsync(Result.Success<StripePaymentMethodWebhookData?>(Card), customers);

        Assert.Single(customers.Stored!.SavedMethods);
    }

    [Fact]
    public async Task A_payment_that_did_not_save_the_card_changes_nothing()
    {
        var customers = new CustomerRepository();

        await HandleAsync(Result.Success<StripePaymentMethodWebhookData?>(null), customers);

        Assert.Null(customers.Stored);
    }

    // La oficina ya tiene una tarjeta elegida por ella: la del alta no la reemplaza.
    [Fact]
    public async Task Does_not_replace_a_card_the_office_already_has()
    {
        var customers = new CustomerRepository();
        await HandleAsync(Result.Success<StripePaymentMethodWebhookData?>(Card), customers);

        await HandleAsync(
            Result.Success<StripePaymentMethodWebhookData?>(
                Card with
                {
                    StripeCustomerId = "cus_2",
                    MethodReference = "pm_2",
                    Last4 = "1111",
                }
            ),
            customers
        );

        Assert.Equal("4242", customers.Stored!.GetDefaultMethod()!.Last4);
        Assert.Single(customers.Stored.SavedMethods);
    }

    [Fact]
    public async Task Retries_when_stripe_cannot_be_read()
    {
        await Assert.ThrowsAsync<DependencyNotReadyException>(() =>
            HandleAsync(
                Result.Failure<StripePaymentMethodWebhookData?>(new Error("Stripe.Checkout.ReadFailed", "down")),
                new CustomerRepository()
            )
        );
    }

    private static Task HandleAsync(Result<StripePaymentMethodWebhookData?> card, CustomerRepository customers) =>
        SaveOnboardingCardHandler.Handle(
            new SaveOnboardingCardCommand(TenantId, Guid.NewGuid(), "cs_1"),
            new CardReader(card),
            customers,
            new FakeUnitOfWork(),
            NullLogger<TenantProviderCustomer>.Instance,
            CancellationToken.None
        );

    private sealed class CardReader(Result<StripePaymentMethodWebhookData?> card) : IStripeCheckoutCardReader
    {
        public Task<Result<StripePaymentMethodWebhookData?>> ReadAsync(
            string checkoutSessionId,
            CancellationToken ct
        ) => Task.FromResult(card);
    }

    private sealed class CustomerRepository : ITenantProviderCustomerRepository
    {
        public TenantProviderCustomer? Stored { get; private set; }

        public Task<TenantProviderCustomer?> GetByTenantAndProviderAsync(
            Guid tenantId,
            PaymentProviderCode code,
            CancellationToken ct = default
        ) => Task.FromResult(Stored);

        public Task<TenantProviderCustomer?> GetByIdAsync(Guid id, Guid tenantId, CancellationToken ct = default) =>
            Task.FromResult(Stored);

        public Task<IReadOnlyList<TenantProviderCustomer>> GetWithMethodsExpiringBeforeAsync(
            DateTime cutoffUtc,
            int batchSize,
            CancellationToken ct = default
        ) => Task.FromResult<IReadOnlyList<TenantProviderCustomer>>([]);

        public Task AddAsync(TenantProviderCustomer customer, CancellationToken ct = default)
        {
            Stored = customer;
            return Task.CompletedTask;
        }
    }
}
