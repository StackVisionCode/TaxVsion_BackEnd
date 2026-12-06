using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using BuildingBlocks.Tenancy;
using Microsoft.Extensions.Logging;
using TaxVision.Subscription.Application.Abstractions;
using TaxVision.Subscription.Infrastructure.ServiceAuth;

namespace TaxVision.Subscription.Infrastructure.Reconciliation;

/// <summary>
/// <see cref="ITenantStatusDirectory"/> contra el directorio interno de Tenant (M2M ServiceOnly). El listado cruza
/// oficinas: el token se pide como plataforma. Las filas sin estado (Tenant viejo) se omiten.
/// </summary>
internal sealed class TenantStatusDirectoryClient(
    HttpClient httpClient,
    ISubscriptionServiceTokenAcquirer tokenAcquirer,
    ILogger<TenantStatusDirectoryClient> logger
) : ITenantStatusDirectory
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };

    public async Task<IReadOnlyList<TenantDirectoryStatus>?> ListPageAsync(
        int page,
        int size,
        CancellationToken ct = default
    )
    {
        var token = await tokenAcquirer.GetTokenAsync(PlatformTenant.Id, ct);
        if (string.IsNullOrEmpty(token))
        {
            logger.LogWarning("Administrative status reconciliation aborted: could not acquire a service token.");
            return null;
        }

        try
        {
            using var request = new HttpRequestMessage(
                HttpMethod.Get,
                $"internal/tenants/directory?page={page}&size={size}"
            );
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

            using var response = await httpClient.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode)
            {
                logger.LogWarning("Tenant directory returned {Status} on page {Page}.", (int)response.StatusCode, page);
                return null;
            }

            var items = await response.Content.ReadFromJsonAsync<List<ItemDto>>(Json, ct);
            return items
                ?.Where(item => item.Status is not null && item.IsActive is not null)
                .Select(item => new TenantDirectoryStatus(item.Id, item.Status!, item.IsActive!.Value, item.Version))
                .ToList();
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            logger.LogWarning(ex, "Tenant directory request failed on page {Page}.", page);
            return null;
        }
    }

    private sealed record ItemDto(Guid Id, string? Status, bool? IsActive, long? Version);
}
