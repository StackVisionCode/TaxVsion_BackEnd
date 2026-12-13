using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.Notification.Application.Email.Sending.Campaign;
using TaxVision.Notification.Infrastructure.Email.Accounts;
using TaxVision.Notification.Infrastructure.Email.Campaign;

namespace TaxVision.Notification.Tests;

// CA-11: el enlace de baja de la campaña sale sin rastreo de clics; el enlace de marketing sí se rastrea.
public sealed class PlatformCampaignEmailProviderTests
{
    [Fact]
    public async Task SendAsync_keeps_the_unsubscribe_link_out_of_click_tracking()
    {
        var handler = new CapturingHandler();
        var provider = new PlatformCampaignEmailProvider(
            new FixedSettings(),
            new NoThrottle(),
            new SingleClientFactory(handler),
            NullLoggerFactory.Instance
        );
        var html =
            "<p><a href=\"https://www.irs.gov/refunds\">IRS</a></p>"
            + "<p><a href=\"https://acme.taxoffix.com/unsubscribe?token=abc\" style=\"color:#3E5F6B;\">Unsubscribe</a></p>";
        var message = new CampaignEmailMessage(
            Guid.NewGuid(),
            "client@example.com",
            "Client",
            "Tax season",
            html,
            null,
            Guid.NewGuid(),
            Guid.NewGuid(),
            "dispatch-1"
        );

        var result = await provider.SendAsync(message);

        Assert.True(result.Accepted);
        using var payload = JsonDocument.Parse(handler.Body!);
        var sentHtml = payload.RootElement.GetProperty("html_body").GetString();
        Assert.Contains(
            "<a href=\"https://acme.taxoffix.com/unsubscribe?token=abc\" style=\"color:#3E5F6B;\" data-no-track no-track>",
            sentHtml
        );
        Assert.Contains("<a href=\"https://www.irs.gov/refunds\">IRS</a>", sentHtml);
    }

    private sealed class FixedSettings : ICampaignEmailSettings
    {
        public Task<CampaignEmailOptions> CurrentAsync(CancellationToken ct) =>
            Task.FromResult(
                new CampaignEmailOptions
                {
                    Provider = "smtp2go-api",
                    Api = new CampaignEmailOptions.ApiOptions
                    {
                        ApiKey = "test-key",
                        FromAddress = "campaigns@taxoffix.test",
                        FromName = "TaxOffix",
                    },
                }
            );
    }

    private sealed class NoThrottle : ICampaignEmailThrottle
    {
        public Task WaitTurnAsync(CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class SingleClientFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) =>
            new(handler, disposeHandler: false) { BaseAddress = new Uri("https://api.smtp2go.test/v3/") };
    }

    private sealed class CapturingHandler : HttpMessageHandler
    {
        public string? Body { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken
        )
        {
            Body = await request.Content!.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{\"data\":{\"succeeded\":1,\"failed\":0}}"),
            };
        }
    }
}
