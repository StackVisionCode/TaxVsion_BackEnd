using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using BuildingBlocks.Infrastructure.Security;
using Microsoft.Extensions.Logging;
using TaxVision.Campaigns.Application.Runs.Abstractions;

namespace TaxVision.Campaigns.Infrastructure.Offices;

/// <summary>Lee el nombre de registro de la oficina en Auth (<c>internal/tenants/{id}/primary-host</c>, M2M).</summary>
public sealed class RegisteredOfficeNameClient(
    HttpClient http,
    IServiceTokenAcquirer tokenAcquirer,
    ILogger<RegisteredOfficeNameClient> logger
) : IRegisteredOfficeNameClient
{
    public async Task<string?> GetAsync(Guid tenantId, CancellationToken ct)
    {
        var token = await tokenAcquirer.GetTokenAsync(tenantId, ct);
        if (string.IsNullOrEmpty(token))
            return null;

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"internal/tenants/{tenantId:D}/primary-host");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using var response = await http.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode)
            {
                logger.LogWarning(
                    "Registered name lookup returned {Status} for tenant {TenantId}.",
                    (int)response.StatusCode,
                    tenantId
                );
                return null;
            }

            var office = await response.Content.ReadFromJsonAsync<OfficeDto>(ct);
            return string.IsNullOrWhiteSpace(office?.OfficeName) ? null : office.OfficeName.Trim();
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            logger.LogWarning(ex, "Could not read the registered name of tenant {TenantId}.", tenantId);
            return null;
        }
    }

    private sealed record OfficeDto(string? OfficeName);
}
