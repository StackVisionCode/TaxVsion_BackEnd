using System.Net;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TaxVision.Connectors.Application.Platform.Providers;
using TaxVision.Connectors.Domain.Providers;
using TaxVision.Connectors.Domain.Shared;
using TaxVision.Connectors.Infrastructure.Providers.OAuth;
using TaxVision.Connectors.Infrastructure.Providers.Platform;
using TaxVision.Connectors.Tests.Providers;

namespace TaxVision.Connectors.Tests.ProviderApps;

/// <summary>Cómo se lee la respuesta de Google y Microsoft al comprobar una app (sus respuestas reales).</summary>
public sealed class MailProviderAppTesterTests
{
    private readonly FakeHttpMessageHandler _http = new();

    [Theory]
    [InlineData("invalid_grant", "Malformed auth code.", MailProviderConnectionOutcome.Succeeded, null)]
    [InlineData(
        "invalid_client",
        "The OAuth client was not found.",
        MailProviderConnectionOutcome.Rejected,
        MailProviderAppFields.ClientId
    )]
    [InlineData(
        "invalid_client",
        "Unauthorized",
        MailProviderConnectionOutcome.Rejected,
        MailProviderAppFields.ClientSecret
    )]
    public async Task Google_tells_which_value_is_wrong(
        string error,
        string description,
        MailProviderConnectionOutcome outcome,
        string? field
    )
    {
        _http.Enqueue(HttpStatusCode.BadRequest, Answer(error, description));

        Assert.Equal(new MailProviderConnectionCheck(outcome, field), await TestAsync(ProviderCode.Gmail));
    }

    [Theory]
    [InlineData("AADSTS90002: Tenant not found.", MailProviderAppFields.DirectoryId)]
    [InlineData("AADSTS700016: Application not found.", MailProviderAppFields.ClientId)]
    public async Task Microsoft_checks_the_app_before_the_secret(string description, string field)
    {
        _http.Enqueue(HttpStatusCode.BadRequest, Answer("unauthorized_client", description));

        Assert.Equal(
            new MailProviderConnectionCheck(MailProviderConnectionOutcome.Rejected, field),
            await TestAsync(ProviderCode.Graph)
        );
        Assert.Single(_http.Requests);
    }

    [Fact]
    public async Task Microsoft_rejects_a_wrong_secret_of_an_app_that_exists()
    {
        _http.Enqueue(HttpStatusCode.OK, "{}");
        _http.Enqueue(HttpStatusCode.Unauthorized, Answer("invalid_client", "AADSTS7000215: Invalid client secret."));

        Assert.Equal(
            new MailProviderConnectionCheck(MailProviderConnectionOutcome.Rejected, MailProviderAppFields.ClientSecret),
            await TestAsync(ProviderCode.Graph)
        );
    }

    [Theory]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    public async Task A_provider_that_is_down_is_not_a_rejection(HttpStatusCode status)
    {
        _http.Enqueue(status, "{}");

        Assert.Equal(MailProviderConnectionOutcome.Unreachable, (await TestAsync(ProviderCode.Gmail)).Outcome);
    }

    private static string Answer(string error, string description) =>
        $$"""{"error":"{{error}}","error_description":"{{description}}"}""";

    private Task<MailProviderConnectionCheck> TestAsync(ProviderCode provider) =>
        new MailProviderAppTester(
            new Clients(_http),
            Options.Create(new GoogleOAuthOptions { RedirectUri = "https://api.example.test/callback" }),
            Options.Create(new MicrosoftOAuthOptions()),
            NullLogger<MailProviderAppTester>.Instance
        ).TestAsync(provider, "client", "secret", null, CancellationToken.None);

    private sealed class Clients(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }
}
