using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TaxVision.PaymentApp.Application.Abstractions.Payments;
using TaxVision.PaymentApp.Domain.PlatformProviders;
using TaxVision.PaymentApp.Domain.ValueObjects;
using TaxVision.PaymentApp.Infrastructure.Providers.PayPal;
using TaxVision.PaymentApp.Infrastructure.Providers.Stripe;

namespace TaxVision.PaymentApp.Infrastructure.Providers.Platform;

/// <summary>
/// Consultas de solo lectura: Stripe <c>GET /v1/account</c>; PayPal pide un token y lee el webhook. Nunca cobra ni
/// registra el cuerpo de la respuesta. Intellipay no tiene una consulta sin efectos.
/// </summary>
public sealed class PlatformProviderConnectionTester(
    IHttpClientFactory clients,
    IOptions<StripeOptions> stripe,
    IOptions<PayPalOptions> payPal,
    ILogger<PlatformProviderConnectionTester> logger
) : IPlatformProviderConnectionTester
{
    public const string ClientName = "platform-provider-test";
    private const string StripeAccountUrl = "https://api.stripe.com/v1/account";

    private static readonly PlatformProviderConnectionCheck Succeeded = new(
        PlatformProviderConnectionOutcome.Succeeded
    );
    private static readonly PlatformProviderConnectionCheck Unreachable = new(
        PlatformProviderConnectionOutcome.Unreachable
    );
    private static readonly PlatformProviderConnectionCheck NotConfigured = new(
        PlatformProviderConnectionOutcome.NotConfigured
    );

    public async Task<PlatformProviderConnectionCheck> TestAsync(
        PaymentProviderCode code,
        IReadOnlyDictionary<string, string>? candidate,
        CancellationToken ct
    )
    {
        try
        {
            return code switch
            {
                PaymentProviderCode.Stripe => await TestStripeAsync(
                    candidate is null ? stripe.Value.SecretKey : ValueOf(candidate, PlatformProviderFields.SecretKey),
                    ct
                ),
                PaymentProviderCode.PayPal => await TestPayPalAsync(candidate ?? PayPalInUse(), ct),
                _ => new PlatformProviderConnectionCheck(PlatformProviderConnectionOutcome.NotTestable),
            };
        }
        catch (Exception ex)
            when (ex is HttpRequestException or JsonException
                || (ex is OperationCanceledException && !ct.IsCancellationRequested)
            )
        {
            logger.LogWarning("Connection test with {Provider} failed: {Failure}", code, ex.GetType().Name);
            return Unreachable;
        }
    }

    private async Task<PlatformProviderConnectionCheck> TestStripeAsync(string? secretKey, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(secretKey))
            return NotConfigured;

        using var request = new HttpRequestMessage(HttpMethod.Get, StripeAccountUrl);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", secretKey);
        using var response = await SendAsync(request, ct);
        return response.StatusCode switch
        {
            HttpStatusCode.Unauthorized => Rejected(PlatformProviderFields.SecretKey),
            // Una llave restringida válida puede no tener permiso de leer la cuenta.
            HttpStatusCode.Forbidden => Succeeded,
            _ => response.IsSuccessStatusCode ? Succeeded : Unreachable,
        };
    }

    private async Task<PlatformProviderConnectionCheck> TestPayPalAsync(
        IReadOnlyDictionary<string, string> values,
        CancellationToken ct
    )
    {
        var baseUrl = ValueOf(values, PlatformProviderFields.BaseUrl)?.TrimEnd('/');
        var clientId = ValueOf(values, PlatformProviderFields.ClientId);
        var clientSecret = ValueOf(values, PlatformProviderFields.ClientSecret);
        if (string.IsNullOrWhiteSpace(baseUrl) || string.IsNullOrWhiteSpace(clientId) || clientSecret is null or "")
            return NotConfigured;

        using var tokenRequest = new HttpRequestMessage(HttpMethod.Post, $"{baseUrl}/v1/oauth2/token");
        tokenRequest.Headers.Authorization = new AuthenticationHeaderValue(
            "Basic",
            Convert.ToBase64String(Encoding.UTF8.GetBytes($"{clientId}:{clientSecret}"))
        );
        tokenRequest.Content = new FormUrlEncodedContent([new("grant_type", "client_credentials")]);
        using var tokenResponse = await SendAsync(tokenRequest, ct);
        if (tokenResponse.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.BadRequest)
            return Rejected(PlatformProviderFields.ClientSecret);
        if (!tokenResponse.IsSuccessStatusCode)
            return Unreachable;

        using var json = JsonDocument.Parse(await tokenResponse.Content.ReadAsStringAsync(ct));
        var token = json.RootElement.TryGetProperty("access_token", out var value) ? value.GetString() : null;
        if (string.IsNullOrWhiteSpace(token))
            return Unreachable;

        var webhookId = ValueOf(values, PlatformProviderFields.WebhookId);
        if (string.IsNullOrWhiteSpace(webhookId))
            return Succeeded;

        using var webhookRequest = new HttpRequestMessage(
            HttpMethod.Get,
            $"{baseUrl}/v1/notifications/webhooks/{Uri.EscapeDataString(webhookId)}"
        );
        webhookRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var webhookResponse = await SendAsync(webhookRequest, ct);
        return webhookResponse.StatusCode switch
        {
            HttpStatusCode.NotFound or HttpStatusCode.BadRequest => Rejected(PlatformProviderFields.WebhookId),
            HttpStatusCode.Forbidden => Succeeded,
            _ => webhookResponse.IsSuccessStatusCode ? Succeeded : Unreachable,
        };
    }

    private Dictionary<string, string> PayPalInUse()
    {
        var current = payPal.Value;
        return new(StringComparer.Ordinal)
        {
            [PlatformProviderFields.BaseUrl] = current.BaseUrl,
            [PlatformProviderFields.ClientId] = current.ClientId,
            [PlatformProviderFields.ClientSecret] = current.ClientSecret,
            [PlatformProviderFields.WebhookId] = current.WebhookId ?? string.Empty,
        };
    }

    private Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
        clients.CreateClient(ClientName).SendAsync(request, ct);

    private static string? ValueOf(IReadOnlyDictionary<string, string> values, string field) =>
        values.TryGetValue(field, out var value) ? value : null;

    private static PlatformProviderConnectionCheck Rejected(string field) =>
        new(PlatformProviderConnectionOutcome.Rejected, field);
}
