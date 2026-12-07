using System.Net;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TaxVision.PaymentApp.Application.Abstractions.Payments;
using TaxVision.PaymentApp.Domain.PlatformProviders;
using TaxVision.PaymentApp.Domain.ValueObjects;
using TaxVision.PaymentApp.Infrastructure.Providers.PayPal;
using TaxVision.PaymentApp.Infrastructure.Providers.Platform;
using TaxVision.PaymentApp.Infrastructure.Providers.Stripe;

namespace TaxVision.PaymentApp.Tests.Infrastructure;

/// <summary>La prueba de conexión solo lee: Stripe la cuenta, PayPal un token y el webhook.</summary>
public sealed class PlatformProviderConnectionTesterTests
{
    private static readonly Dictionary<string, string> PayPal = new()
    {
        [PlatformProviderFields.BaseUrl] = PlatformPaymentProviderDefinitions.PayPalSandboxUrl,
        [PlatformProviderFields.ClientId] = "client",
        [PlatformProviderFields.ClientSecret] = "secret",
        [PlatformProviderFields.WebhookId] = "WH-1",
    };

    [Theory]
    [InlineData(HttpStatusCode.OK, PlatformProviderConnectionOutcome.Succeeded)]
    [InlineData(HttpStatusCode.Forbidden, PlatformProviderConnectionOutcome.Succeeded)]
    [InlineData(HttpStatusCode.Unauthorized, PlatformProviderConnectionOutcome.Rejected)]
    [InlineData(HttpStatusCode.InternalServerError, PlatformProviderConnectionOutcome.Unreachable)]
    public async Task Stripe_is_checked_by_reading_the_account(
        HttpStatusCode status,
        PlatformProviderConnectionOutcome expected
    )
    {
        var http = new Handler(_ => new HttpResponseMessage(status));

        var check = await Tester(http).TestAsync(PaymentProviderCode.Stripe, null, CancellationToken.None);

        Assert.Equal(expected, check.Outcome);
        Assert.Equal(["GET https://api.stripe.com/v1/account"], http.Calls);
    }

    [Fact]
    public async Task PayPal_with_a_webhook_of_another_app_points_at_the_webhook_id()
    {
        var http = new Handler(request =>
            request.Method == HttpMethod.Post
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"access_token\":\"t\"}") }
                : new HttpResponseMessage(HttpStatusCode.NotFound)
        );

        var check = await Tester(http).TestAsync(PaymentProviderCode.PayPal, PayPal, CancellationToken.None);

        Assert.Equal(PlatformProviderConnectionOutcome.Rejected, check.Outcome);
        Assert.Equal(PlatformProviderFields.WebhookId, check.RejectedField);
    }

    [Fact]
    public async Task A_network_failure_is_unreachable_and_intellipay_is_never_called()
    {
        var http = new Handler(_ => throw new HttpRequestException("down"));

        var payPal = await Tester(http).TestAsync(PaymentProviderCode.PayPal, PayPal, CancellationToken.None);
        http.Calls.Clear();
        var intellipay = await Tester(http).TestAsync(PaymentProviderCode.Intellipay, null, CancellationToken.None);

        Assert.Equal(PlatformProviderConnectionOutcome.Unreachable, payPal.Outcome);
        Assert.Equal(PlatformProviderConnectionOutcome.NotTestable, intellipay.Outcome);
        Assert.Empty(http.Calls);
    }

    private static PlatformProviderConnectionTester Tester(Handler handler) =>
        new(
            new Factory(handler),
            Options.Create(new StripeOptions { SecretKey = "sk_test_1234", WebhookSecret = "whsec_1234" }),
            Options.Create(new PayPalOptions { ClientId = "client", ClientSecret = "secret" }),
            NullLogger<PlatformProviderConnectionTester>.Instance
        );

    private sealed class Factory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<string> Calls { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls.Add($"{request.Method} {request.RequestUri}");
            return Task.FromResult(respond(request));
        }
    }
}
