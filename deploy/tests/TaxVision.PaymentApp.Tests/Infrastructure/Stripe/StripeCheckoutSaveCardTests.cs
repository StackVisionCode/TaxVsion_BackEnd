using System.Net;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Stripe;
using TaxVision.PaymentApp.Application.Abstractions.Payments;
using TaxVision.PaymentApp.Domain.ValueObjects;
using TaxVision.PaymentApp.Infrastructure.Providers.Stripe;
using TaxVision.PaymentApp.Tests.TestDoubles;

namespace TaxVision.PaymentApp.Tests.Infrastructure.Stripe;

/// <summary>Alta con renovación automática: la oficina no existe todavía, así que Stripe crea el cliente en el
/// propio checkout y deja la tarjeta guardada para las renovaciones.</summary>
public sealed class StripeCheckoutSaveCardTests
{
    [Fact]
    public async Task Saves_the_card_on_a_new_stripe_customer_when_there_is_no_office_yet()
    {
        var body = await CreateSessionAsync(storeMethod: true);

        Assert.Contains("customer_creation=always", body);
        Assert.Contains("payment_intent_data[setup_future_usage]=off_session", body);
        Assert.Contains("customer_email=", body);
    }

    [Fact]
    public async Task Does_not_save_the_card_when_it_was_not_asked()
    {
        var body = await CreateSessionAsync(storeMethod: false);

        Assert.DoesNotContain("customer_creation", body);
        Assert.DoesNotContain("setup_future_usage", body);
    }

    private static async Task<string> CreateSessionAsync(bool storeMethod)
    {
        var handler = new CapturingHandler();
        var adapter = new StripePaymentAdapter(
            new StripeClient("sk_test_dummy", httpClient: new SystemNetHttpClient(new HttpClient(handler))),
            NullLogger<StripePaymentAdapter>.Instance,
            new FakePaymentAppMetrics()
        );

        var result = await adapter.CreateHostedCheckoutSessionAsync(
            new HostedCheckoutSessionRequest(
                Money.Create(3900, "USD").Value,
                PaymentMethodKind.Card,
                IdempotencyKey.Create("onboarding-checkout-1").Value,
                StatementDescriptor.Create("TAXOFFIX SAAS").Value,
                "buyer@example.com",
                "https://app.example.com/success",
                "https://app.example.com/cancel",
                DateTime.UtcNow.AddHours(24),
                new Dictionary<string, string>(),
                StoreMethodForOffSession: storeMethod
            ),
            CancellationToken.None
        );

        Assert.True(result.IsSuccess);
        return Uri.UnescapeDataString(handler.Body!);
    }

    private sealed class CapturingHandler : HttpMessageHandler
    {
        public string? Body { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Body = await request.Content!.ReadAsStringAsync(ct);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    """{"id":"cs_1","object":"checkout.session","url":"https://checkout.stripe.test/cs_1"}""",
                    Encoding.UTF8,
                    "application/json"
                ),
            };
        }
    }
}
