using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.Logging;
using TaxVision.Postmaster.Application.Feedback;

namespace TaxVision.Postmaster.Infrastructure.Feedback.Smtp2Go;

/// <summary>Lee una fila de actividad con la llave nueva. Nunca registra la llave ni la respuesta.</summary>
public sealed class Smtp2GoActivityApiKeyTester(HttpClient httpClient, ILogger<Smtp2GoActivityApiKeyTester> logger)
    : IActivityApiKeyTester
{
    private const string PermissionDenied = "ENDPOINT_PERMISSION_DENIED";

    public async Task<ActivityApiKeyCheck> TestAsync(string apiKey, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "activity/search")
        {
            Content = JsonContent.Create(new { limit = 1 }),
        };
        request.Headers.Add(Smtp2GoActivityFeedbackPoller.ApiKeyHeader, apiKey);
        try
        {
            using var response = await httpClient.SendAsync(request, ct);
            if (response.IsSuccessStatusCode)
                return ActivityApiKeyCheck.Accepted;

            var body = await response.Content.ReadAsStringAsync(ct);
            if (
                response.StatusCode == HttpStatusCode.Forbidden
                || body.Contains(PermissionDenied, StringComparison.Ordinal)
            )
                return ActivityApiKeyCheck.MissingPermission;

            // SMTP2GO contesta 400 a una llave que no existe, no 401.
            return response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized
                ? ActivityApiKeyCheck.Rejected
                : ActivityApiKeyCheck.Unreachable;
        }
        catch (Exception ex)
            when (ex is HttpRequestException || (ex is OperationCanceledException && !ct.IsCancellationRequested))
        {
            logger.LogWarning("SMTP2GO API key check failed: {Failure}", ex.GetType().Name);
            return ActivityApiKeyCheck.Unreachable;
        }
    }
}
