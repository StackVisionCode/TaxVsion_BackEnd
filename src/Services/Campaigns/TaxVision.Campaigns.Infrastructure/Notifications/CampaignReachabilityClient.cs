using System.Net.Http.Headers;
using System.Net.Http.Json;
using BuildingBlocks.Infrastructure.Security;
using Microsoft.Extensions.Logging;
using TaxVision.Campaigns.Application.Runs.Abstractions;
using TaxVision.Campaigns.Domain.Campaigns;

namespace TaxVision.Campaigns.Infrastructure.Notifications;

/// <summary>
/// Cliente M2M de <c>POST internal/notifications/campaign-reachability</c> (ServiceOnly, la oficina sale del token de
/// servicio; no pasa por el Gateway). Lotes de 500. Ante cualquier fallo el resultado sale incompleto: la vista
/// previa muestra los recuentos sin los motivos de Notification, nunca un error.
/// </summary>
public sealed class CampaignReachabilityClient(
    HttpClient http,
    IServiceTokenAcquirer tokenAcquirer,
    ILogger<CampaignReachabilityClient> logger
) : ICampaignReachabilityClient
{
    private const int BatchSize = 500;
    private const string Path = "internal/notifications/campaign-reachability";

    public async Task<CampaignReachabilityLookup> GetAsync(
        Guid tenantId,
        IReadOnlyCollection<Guid> customerIds,
        CampaignPurpose? purpose,
        int deviceMaxIdleDays,
        CancellationToken ct
    )
    {
        var token = await tokenAcquirer.GetTokenAsync(tenantId, ct);
        if (string.IsNullOrWhiteSpace(token))
        {
            logger.LogWarning("No service token for tenant {TenantId}; campaign reachability unavailable.", tenantId);
            return CampaignReachabilityLookup.Unavailable;
        }

        var found = new Dictionary<Guid, CustomerChannelReach>();
        foreach (var batch in customerIds.Chunk(BatchSize))
        {
            var page = await PostAsync(tenantId, token, batch, purpose, deviceMaxIdleDays, ct);
            if (page is null)
                return new CampaignReachabilityLookup(found, false);
            foreach (var customer in page.Customers)
                found[customer.CustomerId] = new CustomerChannelReach(
                    customer.Push.Reachable ? null : customer.Push.Reason,
                    customer.InApp.Reachable ? null : customer.InApp.Reason
                );
        }
        return new CampaignReachabilityLookup(found, true);
    }

    private async Task<ReachabilityPage?> PostAsync(
        Guid tenantId,
        string token,
        IReadOnlyList<Guid> batch,
        CampaignPurpose? purpose,
        int deviceMaxIdleDays,
        CancellationToken ct
    )
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, Path)
            {
                Content = JsonContent.Create(new ReachabilityRequest(batch, purpose?.ToString(), deviceMaxIdleDays)),
            };
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using var response = await http.SendAsync(request, ct);
            if (response.IsSuccessStatusCode)
                return await response.Content.ReadFromJsonAsync<ReachabilityPage>(ct);
            logger.LogWarning(
                "Campaign reachability returned {StatusCode} for tenant {TenantId}.",
                (int)response.StatusCode,
                tenantId
            );
            return null;
        }
        catch (Exception ex)
            when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            logger.LogWarning(
                ex,
                "Could not reach Notification for tenant {TenantId}; reachability unknown.",
                tenantId
            );
            return null;
        }
    }

    private sealed record ReachabilityRequest(IReadOnlyList<Guid> CustomerIds, string? Purpose, int DeviceMaxIdleDays);

    // Forma parcial de la respuesta de Notification (solo lo que se usa).
    private sealed record ReachabilityPage(List<ReachabilityCustomer> Customers);

    private sealed record ReachabilityCustomer(Guid CustomerId, ReachabilityChannel Push, ReachabilityChannel InApp);

    private sealed record ReachabilityChannel(bool Reachable, string? Reason);
}
