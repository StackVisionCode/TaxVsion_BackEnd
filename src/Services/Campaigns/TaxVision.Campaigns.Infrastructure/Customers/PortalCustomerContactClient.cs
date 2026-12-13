using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.Extensions.Logging;
using TaxVision.Campaigns.Application.Portal;

namespace TaxVision.Campaigns.Infrastructure.Customers;

/// <summary>
/// PB-13: lee el correo y el teléfono de la ficha del cliente del portal con su propio bearer
/// (<c>GET /customers/me/contact</c>); el cliente sale del token, nunca de la petición.
/// </summary>
public sealed class PortalCustomerContactClient(HttpClient http, ILogger<PortalCustomerContactClient> logger)
    : IPortalCustomerContactClient
{
    public async Task<PortalCustomerContact?> GetAsync(string? callerBearerToken, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(callerBearerToken))
            return null;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "customers/me/contact");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", callerBearerToken);
            using var response = await http.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode)
            {
                logger.LogWarning(
                    "Customer contact returned {StatusCode} for a portal client.",
                    (int)response.StatusCode
                );
                return null;
            }

            var body = await response.Content.ReadFromJsonAsync<ContactDto>(ct);
            return body is null ? null : new PortalCustomerContact(body.PrimaryEmail, body.PrimaryPhone);
        }
        catch (Exception ex)
            when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            logger.LogWarning(ex, "Could not reach Customer to read a portal client's contact.");
            return null;
        }
    }

    private sealed record ContactDto(string? PrimaryEmail, string? PrimaryPhone);
}
