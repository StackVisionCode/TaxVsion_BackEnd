using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using BuildingBlocks.Results;
using Microsoft.Extensions.Logging;
using TaxVision.Notification.Application.Abstractions;
using TaxVision.Notification.Application.Push.Apple;

namespace TaxVision.Notification.Infrastructure.Push;

/// <summary>Push VoIP directo a APNs por HTTP/2: Firebase no los envía.</summary>
public sealed class ApnsVoipPushSender(
    IHttpClientFactory httpClients,
    ApnsTokenProvider tokens,
    IAppleCallPushSettings settings,
    ILogger<ApnsVoipPushSender> logger
) : IVoipPushSender
{
    public const string HttpClientName = "apns-voip";
    private const string ExpiredToken = "ExpiredProviderToken";

    public async Task<Result> SendAsync(VoipPushMessage message, CancellationToken ct = default)
    {
        if (
            await settings.CurrentAsync(ct) is not { Enabled: true } current
            || tokens.Get(current) is not { } providerToken
        )
            return Result.Failure(new Error(PushErrorCodes.NotConfigured, "APNs VoIP is not configured."));

        using var request = BuildRequest(message, providerToken, current);
        using var response = await httpClients.CreateClient(HttpClientName).SendAsync(request, ct);
        if (response.IsSuccessStatusCode)
            return Result.Success();

        var reason = await ReasonAsync(response, ct);
        if (reason == ExpiredToken)
            tokens.Discard(providerToken);
        return Failure((int)response.StatusCode, reason);
    }

    internal static HttpRequestMessage BuildRequest(
        VoipPushMessage message,
        string providerToken,
        AppleCallPushCredentials current
    )
    {
        var payload = new Dictionary<string, object> { ["aps"] = new Dictionary<string, string>() };
        foreach (var (key, value) in message.Data)
            payload[key] = value;

        var request = new HttpRequestMessage(
            HttpMethod.Post,
            new Uri(current.Host, $"/3/device/{Uri.EscapeDataString(message.Token)}")
        )
        {
            Version = HttpVersion.Version20,
            VersionPolicy = HttpVersionPolicy.RequestVersionExact,
            Content = new ByteArrayContent(JsonSerializer.SerializeToUtf8Bytes(payload)),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("bearer", providerToken);
        request.Headers.Add("apns-push-type", "voip");
        request.Headers.Add("apns-topic", current.Topic);
        request.Headers.Add("apns-priority", "10");
        var expiration = new DateTimeOffset(DateTime.SpecifyKind(message.ExpiresAtUtc, DateTimeKind.Utc));
        request.Headers.Add("apns-expiration", expiration.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture));
        return request;
    }

    private Result Failure(int status, string reason)
    {
        var code = status switch
        {
            410 => PushErrorCodes.TokenInvalid,
            403 when reason == ExpiredToken => PushErrorCodes.Unavailable,
            403 => PushErrorCodes.ThirdPartyAuthError,
            429 => PushErrorCodes.QuotaExceeded,
            >= 500 => PushErrorCodes.Unavailable,
            // BadDeviceToken también sale con el entorno equivocado: revocar aquí apagaría todos los iPhone.
            _ => PushErrorCodes.InvalidArgument,
        };
        if (code is PushErrorCodes.ThirdPartyAuthError or PushErrorCodes.InvalidArgument)
            logger.LogError(
                "APNs rejected a VoIP push: {Status} {Reason}. Check the key, topic and sandbox setting.",
                status,
                reason
            );
        return Result.Failure(new Error(code, $"APNs {status} {reason}"));
    }

    internal static async Task<string> ReasonAsync(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            return body.RootElement.TryGetProperty("reason", out var reason)
                ? reason.GetString() ?? string.Empty
                : string.Empty;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return string.Empty;
        }
    }
}
