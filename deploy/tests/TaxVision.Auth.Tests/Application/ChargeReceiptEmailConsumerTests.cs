using BuildingBlocks.Messaging.AuthIntegrationEvents;
using BuildingBlocks.Messaging.PaymentAppIntegrationEvents;
using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.Auth.Application.Subscriptions.IntegrationEvents;
using TaxVision.Auth.Domain.Users;

namespace TaxVision.Auth.Tests.Application;

/// <summary>El recibo de un cobro llega al admin principal con el importe, lo cobrado y el historial de cobros.</summary>
public sealed class ChargeReceiptEmailConsumerTests
{
    private static readonly Guid TenantId = Guid.NewGuid();
    private static readonly DateTime PaidAt = new(2026, 12, 13, 18, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task A_confirmed_charge_sends_its_receipt_to_the_primary_admin()
    {
        var charge = Charge();

        var request = await Handle(charge, WithOwner());

        Assert.NotNull(request);
        Assert.Equal("owner@office.com", request.Email);
        Assert.Equal("Carlos", request.FirstName);
        Assert.Equal(SaaSPaymentSucceededIntegrationEvent.EmailReason, request.Reason);
        Assert.Equal("$25.00", request.Amount);
        Assert.Equal(("WalletTopUp", charge.SaaSPaymentId), (request.PaymentType, request.SaaSPaymentId));
        Assert.Equal(PaidAt, request.DateChargedAtUtc);
        Assert.Equal(("$3.00", "Promo code"), (request.DiscountAmount, request.DiscountLabel));
        Assert.Equal("https://www.taxoffix.io/account/billing", request.ReceiptUrl);
    }

    [Fact]
    public async Task A_charge_that_does_not_ask_for_it_sends_nothing()
    {
        Assert.Null(await Handle(Charge() with { EmailReceipt = false }, WithOwner()));
    }

    [Fact]
    public async Task Without_a_primary_admin_nothing_is_sent()
    {
        Assert.Null(await Handle(Charge(), new InMemoryUserRepository()));
    }

    private static SaaSPaymentSucceededIntegrationEvent Charge() =>
        new()
        {
            TenantId = TenantId,
            SaaSPaymentId = Guid.NewGuid(),
            OfficeName = "Acme Tax",
            PaymentType = "WalletTopUp",
            AmountPaidCents = 2500,
            Currency = "USD",
            PaidAtUtc = PaidAt,
            ProviderReferenceMask = "1234",
            DiscountAmountCents = 300,
            DiscountSource = "Code",
            DiscountLabel = "Promo code",
            EmailReceipt = true,
        };

    private static async Task<TenantSubscriptionEmailRequestedIntegrationEvent?> Handle(
        SaaSPaymentSucceededIntegrationEvent evt,
        InMemoryUserRepository users
    )
    {
        var bus = new FakeMessageBus();
        await ChargeReceiptEmailConsumer.Handle(
            evt,
            users,
            bus,
            FixedPlatformSettings.For("taxoffix.io"),
            new FakeCorrelationContext(),
            NullLogger<SaaSPaymentSucceededIntegrationEvent>.Instance,
            CancellationToken.None
        );
        return bus.Published.OfType<TenantSubscriptionEmailRequestedIntegrationEvent>().SingleOrDefault();
    }

    private static InMemoryUserRepository WithOwner()
    {
        var users = new InMemoryUserRepository();
        users.Add(
            User.Register(TenantId, "Carlos", "Castillo", "owner@office.com", "hash", UserActorType.TenantAdmin).Value
        );
        return users;
    }
}
