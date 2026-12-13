using System.Net;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TaxVision.Connectors.Application.OAuth;
using TaxVision.Connectors.Infrastructure.Providers.OAuth;
using TaxVision.Connectors.Tests.Providers;

namespace TaxVision.Connectors.Tests.OAuth;

public class GoogleOAuthClientTests
{
    private static GoogleOAuthClient CreateClient(FakeHttpMessageHandler handler) =>
        new(
            new HttpClient(handler),
            Options.Create(
                new GoogleOAuthOptions
                {
                    ClientId = "client-id",
                    ClientSecret = "client-secret",
                    TokenEndpoint = "https://oauth2.googleapis.com/token",
                }
            ),
            NullLogger<GoogleOAuthClient>.Instance
        );

    [Fact]
    public async Task RefreshAccessTokenAsync_ParsesTokenResponse()
    {
        var handler = new FakeHttpMessageHandler();
        handler.Enqueue(HttpStatusCode.OK, """{ "access_token": "at", "expires_in": 3600 }""");

        var grant = await CreateClient(handler).RefreshAccessTokenAsync("refresh-token", "granted-scope");

        Assert.Equal("at", grant.AccessToken);
        Assert.Equal(3600, grant.ExpiresInSeconds);
    }

    [Fact]
    public async Task ExchangeAuthorizationCodeAsync_SendsAuthorizationCodeGrant()
    {
        var handler = new FakeHttpMessageHandler();
        string? capturedBody = null;
        // Captura el body sincrónicamente dentro del responder — HttpClient.PostAsync dispone el
        // content de la request tras completar, así que leerlo después de awaitear el client ya
        // tira ObjectDisposedException (mismo hallazgo que Fase 6, GmailApiClientTests).
        handler.Enqueue(request =>
        {
            capturedBody = request.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{ "access_token": "at", "refresh_token": "rt", "expires_in": 3600 }"""),
            };
        });

        var grant = await CreateClient(handler)
            .ExchangeAuthorizationCodeAsync(
                "auth-code",
                "https://api.example.com/connectors/oauth/callback/gmail",
                "pkce-verifier"
            );

        Assert.Equal("at", grant.AccessToken);
        Assert.Equal("rt", grant.RefreshToken);
        Assert.Contains("grant_type=authorization_code", capturedBody);
        Assert.Contains("code=auth-code", capturedBody);
        Assert.Contains("code_verifier=pkce-verifier", capturedBody);
    }

    [Fact]
    public void BuildAuthorizationUrl_CarriesThePkceChallenge()
    {
        var url = CreateClient(new FakeHttpMessageHandler()).BuildAuthorizationUrl("state-1", "challenge-1");

        Assert.Contains("code_challenge=challenge-1&code_challenge_method=S256", url);
    }

    [Fact]
    public async Task ExchangeAuthorizationCodeAsync_OnFailure_ThrowsOAuthProviderException()
    {
        var handler = new FakeHttpMessageHandler();
        handler.Enqueue(HttpStatusCode.BadRequest, "{}");

        await Assert.ThrowsAsync<TaxVision.Connectors.Application.OAuth.OAuthProviderException>(() =>
            CreateClient(handler).ExchangeAuthorizationCodeAsync("bad-code", "https://redirect")
        );
    }

    [Fact]
    public async Task RefreshAccessTokenAsync_WhenGoogleRevokedOrExpiredTheGrant_RequiresReconnect()
    {
        var handler = new FakeHttpMessageHandler();
        handler.Enqueue(
            HttpStatusCode.BadRequest,
            """{ "error": "invalid_grant", "error_description": "Token has been expired or revoked." }"""
        );

        var ex = await Assert.ThrowsAsync<OAuthProviderException>(() =>
            CreateClient(handler).RefreshAccessTokenAsync("refresh-token", "granted-scope")
        );

        Assert.True(ex.RequiresReconnect);
        Assert.Contains("invalid_grant", ex.Message);
    }

    [Theory]
    [InlineData(
        HttpStatusCode.Unauthorized,
        """{ "error": "invalid_client", "error_description": "The OAuth client was not found." }"""
    )]
    [InlineData(HttpStatusCode.BadRequest, """{ "error": "unauthorized_client" }""")]
    // Google no usa los códigos de interacción de Entra: si apareciera uno, no se trata como de la cuenta.
    [InlineData(HttpStatusCode.BadRequest, """{ "error": "interaction_required" }""")]
    [InlineData(HttpStatusCode.TooManyRequests, """{ "error": "rate_limit_exceeded" }""")]
    [InlineData(HttpStatusCode.InternalServerError, "")]
    public async Task RefreshAccessTokenAsync_WhenTheFailureIsNotTheAccounts_DoesNotRequireReconnect(
        HttpStatusCode status,
        string body
    )
    {
        var handler = new FakeHttpMessageHandler();
        handler.Enqueue(status, body);

        var ex = await Assert.ThrowsAsync<OAuthProviderException>(() =>
            CreateClient(handler).RefreshAccessTokenAsync("refresh-token", "granted-scope")
        );

        Assert.False(ex.RequiresReconnect);
    }
}
