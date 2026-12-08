using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using TaxVision.Signature.Application.Abstractions.Sealing;
using TaxVision.Signature.Application.StorageSpace;

namespace TaxVision.Signature.Infrastructure.Sealing.HttpClients;

/// <summary><c>PUT internal/storage/reservations/{id}</c> de CloudStorage con el token M2M de la oficina.</summary>
internal sealed class SignatureStorageSpaceClient(
    HttpClient httpClient,
    ISignatureServiceTokenAcquirer tokenAcquirer,
    ILogger<SignatureStorageSpaceClient> logger
) : ISignatureStorageSpaceClient
{
    public async Task<StorageSpaceAnswer?> ReserveAsync(
        Guid tenantId,
        Guid reservationId,
        long bytes,
        CancellationToken ct
    )
    {
        try
        {
            var token = await tokenAcquirer.GetTokenAsync(tenantId, ct);
            if (string.IsNullOrEmpty(token))
                return null;

            using var request = new HttpRequestMessage(HttpMethod.Put, $"internal/storage/reservations/{reservationId}")
            {
                Content = JsonContent.Create(new { requestingService = SignatureStorage.RequestingService, bytes }),
            };
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

            using var response = await httpClient.SendAsync(request, ct);
            if (response.IsSuccessStatusCode)
                return await response.Content.ReadFromJsonAsync<StorageSpaceAnswer>(ct);

            logger.LogWarning(
                "CloudStorage did not reserve space for request {RequestId} ({Status}).",
                reservationId,
                (int)response.StatusCode
            );
            return null;
        }
        catch (Exception ex)
            when (ex is HttpRequestException or JsonException
                || (ex is TaskCanceledException && !ct.IsCancellationRequested)
            )
        {
            logger.LogWarning(ex, "Could not reserve space for request {RequestId}.", reservationId);
            return null;
        }
    }
}
