using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TaxVision.Sms.Application.Platform.Providers;
using TaxVision.Sms.Domain.Providers;

namespace TaxVision.Sms.Infrastructure.Providers.Platform;

/// <summary>
/// Consultas de solo lectura: Twilio lee la cuenta e Infobip el saldo. Nunca envía un SMS ni registra la respuesta.
/// El genérico y Textmaxx no tienen una consulta sin efectos.
/// </summary>
public sealed class SmsProviderConnectionTester(
    IHttpClientFactory clients,
    IOptions<SmsProvidersOptions> options,
    ILogger<SmsProviderConnectionTester> logger
) : ISmsProviderConnectionTester
{
    public const string ClientName = "sms-provider-test";
    private const string TwilioBaseUrl = "https://api.twilio.com";

    private static readonly SmsProviderConnectionCheck NotConfigured = new(SmsProviderConnectionOutcome.NotConfigured);

    public async Task<SmsProviderConnectionCheck> TestAsync(
        string code,
        IReadOnlyDictionary<string, string>? candidate,
        CancellationToken ct
    )
    {
        var inUse = options.Value.Providers.GetValueOrDefault(code);
        var credential = candidate is null
            ? inUse?.Auth.Credential
            : SmsProviderOptionsOverlay.CredentialOf(candidate, candidate);
        var baseUrl = candidate is null ? inUse?.BaseUrl : candidate.GetValueOrDefault(SmsProviderFields.BaseUrl);
        try
        {
            return code switch
            {
                "twilio" => await TestTwilioAsync(credential, ct),
                "infobip" => await TestInfobipAsync(baseUrl, credential, ct),
                _ => new SmsProviderConnectionCheck(SmsProviderConnectionOutcome.NotTestable),
            };
        }
        catch (Exception ex)
            when (ex is HttpRequestException or InvalidOperationException or UriFormatException
                || (ex is OperationCanceledException && !ct.IsCancellationRequested)
            )
        {
            logger.LogWarning("Connection test with {Provider} failed: {Failure}", code, ex.GetType().Name);
            return new SmsProviderConnectionCheck(SmsProviderConnectionOutcome.Unreachable);
        }
    }

    private async Task<SmsProviderConnectionCheck> TestTwilioAsync(string? credential, CancellationToken ct)
    {
        var separator = credential?.IndexOf(':') ?? -1;
        if (separator <= 0)
            return NotConfigured;

        var sid = Uri.EscapeDataString(credential![..separator]);
        var status = await GetAsync(
            $"{TwilioBaseUrl}/2010-04-01/Accounts/{sid}.json",
            new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes(credential))),
            ct
        );
        return status == HttpStatusCode.NotFound
            ? Rejected(SmsProviderFields.AccountSid)
            : Check(status, SmsProviderFields.AuthToken);
    }

    private async Task<SmsProviderConnectionCheck> TestInfobipAsync(
        string? baseUrl,
        string? apiKey,
        CancellationToken ct
    )
    {
        if (string.IsNullOrWhiteSpace(baseUrl) || string.IsNullOrWhiteSpace(apiKey))
            return NotConfigured;

        var status = await GetAsync(
            $"{baseUrl.TrimEnd('/')}/account/1/balance",
            new AuthenticationHeaderValue("App", apiKey),
            ct
        );
        return Check(status, SmsProviderFields.ApiKey);
    }

    private async Task<HttpStatusCode> GetAsync(string url, AuthenticationHeaderValue auth, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Authorization = auth;
        using var response = await clients.CreateClient(ClientName).SendAsync(request, ct);
        return response.StatusCode;
    }

    // 403: la credencial vale, pero no tiene permiso para esta consulta.
    private static SmsProviderConnectionCheck Check(HttpStatusCode status, string secretField) =>
        status == HttpStatusCode.Unauthorized ? Rejected(secretField)
        : status == HttpStatusCode.Forbidden || (int)status is >= 200 and < 300
            ? new SmsProviderConnectionCheck(SmsProviderConnectionOutcome.Succeeded)
        : new SmsProviderConnectionCheck(SmsProviderConnectionOutcome.Unreachable);

    private static SmsProviderConnectionCheck Rejected(string field) =>
        new(SmsProviderConnectionOutcome.Rejected, field);
}
