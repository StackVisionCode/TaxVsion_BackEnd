using System.Net;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.Subscription.Application.Abstractions;
using TaxVision.Subscription.Infrastructure.PaymentApp;
using TaxVision.Subscription.Infrastructure.ServiceAuth;

namespace TaxVision.Subscription.Tests.Infrastructure;

/// <summary>La tarjeta con la que se cobra, pedida a PaymentApp.</summary>
public sealed class SavedCardClientTests
{
    private const string Methods = """
        [
          {"providerCode":"PayPal","brand":"PayPal","last4":"carl","expMonth":0,"expYear":0,"isDefault":true},
          {"providerCode":"Stripe","brand":"mastercard","last4":"4444","expMonth":1,"expYear":2030,"isDefault":false},
          {"providerCode":"Stripe","brand":"visa","last4":"4242","expMonth":12,"expYear":2034,"isDefault":true}
        ]
        """;

    [Fact]
    public async Task Returns_the_default_card_of_the_provider()
    {
        Uri? asked = null;
        var tenantId = Guid.NewGuid();
        var client = Build(request =>
        {
            asked = request.RequestUri;
            return Json(HttpStatusCode.OK, Methods);
        });

        var card = await client.GetDefaultAsync(tenantId, "stripe");

        Assert.Equal(new SavedCard("visa", "4242", 12, 2034), card);
        Assert.Equal($"/internal/payment-methods?tenantId={tenantId}", asked!.PathAndQuery);
    }

    [Fact]
    public async Task A_paypal_account_is_not_a_card() =>
        Assert.Null(await Build(_ => Json(HttpStatusCode.OK, Methods)).GetDefaultAsync(Guid.NewGuid(), "paypal"));

    [Fact]
    public async Task A_failure_leaves_the_screen_without_a_card()
    {
        Assert.Null(await Build(_ => Json(HttpStatusCode.BadGateway, "")).GetDefaultAsync(Guid.NewGuid(), "stripe"));
        Assert.Null(await Build(_ => Json(HttpStatusCode.OK, "<html>")).GetDefaultAsync(Guid.NewGuid(), "stripe"));
        Assert.Null(await Build(_ => throw new HttpRequestException("down")).GetDefaultAsync(Guid.NewGuid(), "stripe"));
        Assert.Null(await Build(_ => throw new TaskCanceledException()).GetDefaultAsync(Guid.NewGuid(), "stripe"));
    }

    private static PaymentAppSavedCardClient Build(Func<HttpRequestMessage, HttpResponseMessage> respond) =>
        new(
            new HttpClient(new StubHandler(respond)) { BaseAddress = new Uri("http://paymentapp/") },
            new FakeTokenAcquirer(),
            NullLogger<PaymentAppSavedCardClient>.Instance
        );

    private static HttpResponseMessage Json(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private sealed class FakeTokenAcquirer : ISubscriptionServiceTokenAcquirer
    {
        public Task<string?> GetTokenAsync(Guid tenantId, CancellationToken ct = default) =>
            Task.FromResult<string?>("token");
    }

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(respond(request));
    }
}
