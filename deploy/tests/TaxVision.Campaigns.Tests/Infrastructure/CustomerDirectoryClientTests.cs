using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.Campaigns.Infrastructure.Customers;

namespace TaxVision.Campaigns.Tests.Infrastructure;

// DP-05: Campaigns no fija el idioma del cliente; sin idioma, Customer aplica En.
public sealed class CustomerDirectoryClientTests
{
    private sealed class CapturingHandler : HttpMessageHandler
    {
        public string? Body { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Body = await request.Content!.ReadAsStringAsync(ct);
            return new HttpResponseMessage(HttpStatusCode.Created)
            {
                Content = new StringContent(
                    JsonSerializer.Serialize(new { id = Guid.NewGuid() }),
                    System.Text.Encoding.UTF8,
                    "application/json"
                ),
            };
        }
    }

    [Fact]
    public async Task Creating_a_client_does_not_send_a_fixed_language()
    {
        var handler = new CapturingHandler();
        var client = new CustomerDirectoryClient(
            new HttpClient(handler) { BaseAddress = new Uri("http://customer/") },
            NullLogger<CustomerDirectoryClient>.Instance
        );

        await client.CreateIndividualAsync(Guid.NewGuid(), "token", "Ada Lovelace", "ada@example.com", null);

        using var body = JsonDocument.Parse(handler.Body!);
        Assert.False(body.RootElement.TryGetProperty("language", out _));
        Assert.False(body.RootElement.TryGetProperty("Language", out _));
    }
}
