using Microsoft.Extensions.Logging;
using TaxVision.Notification.Application.Push.Apple;

namespace TaxVision.Notification.Infrastructure.Push;

/// <summary>
/// Envía a un teléfono que no existe. Apple revisa la clave antes que el teléfono: si solo se queja del teléfono, la
/// clave sirve y no sonó nada.
/// </summary>
public sealed class AppleCallPushTester(
    IHttpClientFactory httpClients,
    TimeProvider clock,
    ILogger<AppleCallPushTester> logger
) : IAppleCallPushTester
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);
    private static readonly string NoPhone = new('0', 64);

    public async Task<AppleCallPushCheck> TestAsync(AppleCallPushCredentials credentials, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(Timeout);
        try
        {
            var now = clock.GetUtcNow();
            using var request = ApnsVoipPushSender.BuildRequest(
                new(NoPhone, new Dictionary<string, string>(), now.UtcDateTime),
                ApnsTokenProvider.Sign(credentials, now),
                credentials
            );
            using var response = await httpClients
                .CreateClient(ApnsVoipPushSender.HttpClientName)
                .SendAsync(request, limit.Token);
            var reason = response.IsSuccessStatusCode
                ? string.Empty
                : await ApnsVoipPushSender.ReasonAsync(response, limit.Token);
            return Classify((int)response.StatusCode, reason);
        }
        catch (Exception ex)
            when (ex is HttpRequestException or IOException
                || (ex is OperationCanceledException && !ct.IsCancellationRequested)
            )
        {
            logger.LogWarning("Apple key test failed: {Failure}", ex.GetType().Name);
            return new(AppleCallPushOutcome.Unreachable);
        }
    }

    internal static AppleCallPushCheck Classify(int status, string reason) =>
        (status, reason) switch
        {
            (>= 200 and < 300, _) or (410, _) => new(AppleCallPushOutcome.Succeeded),
            (400, "BadDeviceToken" or "DeviceTokenNotForTopic") => new(AppleCallPushOutcome.Succeeded),
            (400, "BadTopic" or "TopicDisallowed") => new(AppleCallPushOutcome.Rejected, "bundleId"),
            (403, "BadEnvironmentKeyInToken") => new(AppleCallPushOutcome.Rejected, "environment"),
            (403, _) => new(AppleCallPushOutcome.Rejected, "privateKey"),
            _ => new(AppleCallPushOutcome.Unreachable),
        };
}
