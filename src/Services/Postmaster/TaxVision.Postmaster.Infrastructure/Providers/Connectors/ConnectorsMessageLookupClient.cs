using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using TaxVision.Postmaster.Application.Abstractions;
using TaxVision.Postmaster.Infrastructure.Providers.Assets;

namespace TaxVision.Postmaster.Infrastructure.Providers.Connectors;

/// <summary>
/// <see cref="IConnectorsMessageLookup"/> por el M2M de Connectors, con el mismo token de servicio que el envío.
/// Cualquier fallo de red o respuesta inesperada es <see cref="MessageLookupOutcome.Unavailable"/>: se reintenta luego.
/// </summary>
public sealed class ConnectorsMessageLookupClient(
    HttpClient httpClient,
    IPostmasterServiceTokenAcquirer tokenAcquirer,
    ILogger<ConnectorsMessageLookupClient> logger
) : IConnectorsMessageLookup
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<MessageLookupOutcome> LookupAsync(
        Guid tenantId,
        Guid accountId,
        string internetMessageId,
        CancellationToken ct
    )
    {
        var token = await tokenAcquirer.GetTokenAsync(tenantId, ct);
        if (string.IsNullOrEmpty(token))
            return MessageLookupOutcome.Unavailable;

        try
        {
            using var request = new HttpRequestMessage(
                HttpMethod.Post,
                $"connectors/accounts/{accountId}/messages/lookup"
            )
            {
                Content = JsonContent.Create(new LookupRequest(tenantId, internetMessageId), options: Json),
            };
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using var response = await httpClient.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode)
                return MessageLookupOutcome.Unavailable;
            var payload = await response.Content.ReadFromJsonAsync<LookupResponse>(Json, ct);
            return Parse(payload?.Outcome);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            logger.LogWarning(ex, "Connectors message lookup failed for account {AccountId}.", accountId);
            return MessageLookupOutcome.Unavailable;
        }
    }

    private static MessageLookupOutcome Parse(string? outcome) =>
        outcome?.ToLowerInvariant() switch
        {
            "found" => MessageLookupOutcome.Found,
            "notfound" => MessageLookupOutcome.NotFound,
            "unsupported" => MessageLookupOutcome.Unsupported,
            _ => MessageLookupOutcome.Unavailable,
        };

    private sealed record LookupRequest(Guid TenantId, string InternetMessageId);

    private sealed record LookupResponse(string? Outcome);
}
