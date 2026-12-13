using System.Net;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Stripe;
using TaxVision.PaymentApp.Infrastructure.Providers.Stripe;
using TaxVision.PaymentApp.Tests.TestDoubles;

namespace TaxVision.PaymentApp.Tests.Infrastructure.Stripe;

/// <summary>CP-06: al purgar una oficina se borra su customer en Stripe; si ya no está, no es un error.</summary>
public sealed class StripePaymentAdapterCustomerDeletionTests
{
    [Fact]
    public async Task Deletes_the_customer()
    {
        var handler = new ReplyHandler(HttpStatusCode.OK, """{"id":"cus_1","object":"customer","deleted":true}""");

        var result = await Adapter(handler).DeleteCustomerAsync("cus_1", CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal((HttpMethod.Delete, "/v1/customers/cus_1"), Assert.Single(handler.Requests));
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, "resource_missing", true)]
    [InlineData(HttpStatusCode.Unauthorized, "invalid_key", false)]
    public async Task A_missing_customer_is_success_and_any_other_error_fails(
        HttpStatusCode status,
        string code,
        bool success
    )
    {
        var body = $$$"""{"error":{"type":"invalid_request_error","code":"{{{code}}}","message":"No."}}""";

        var result = await Adapter(new ReplyHandler(status, body)).DeleteCustomerAsync("cus_1", CancellationToken.None);

        Assert.Equal(success, result.IsSuccess);
    }

    private static StripePaymentAdapter Adapter(HttpMessageHandler handler) =>
        new(
            new StripeClient("sk_test_dummy", httpClient: new SystemNetHttpClient(new HttpClient(handler))),
            NullLogger<StripePaymentAdapter>.Instance,
            new FakePaymentAppMetrics()
        );

    private sealed class ReplyHandler(HttpStatusCode status, string body) : HttpMessageHandler
    {
        public List<(HttpMethod, string)> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add((request.Method, request.RequestUri!.AbsolutePath));
            return Task.FromResult(
                new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") }
            );
        }
    }
}
