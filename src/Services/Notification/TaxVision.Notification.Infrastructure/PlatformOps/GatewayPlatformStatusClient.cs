using System.Net.Http.Headers;
using System.Net.Http.Json;
using BuildingBlocks.Infrastructure.Security;
using BuildingBlocks.Platform.Ops;
using BuildingBlocks.Tenancy;
using Microsoft.Extensions.Logging;
using TaxVision.Notification.Application.PlatformOps;

namespace TaxVision.Notification.Infrastructure.PlatformOps;

/// <summary>
/// Lee <c>/platform/system/messaging</c> y <c>/platform/system/jobs</c> del Gateway con el token de servicio de
/// Notification (tenant de plataforma). Si una de las dos falla se sigue con la otra; si fallan las dos, null.
/// </summary>
internal sealed class GatewayPlatformStatusClient(
    HttpClient http,
    IServiceTokenAcquirer tokens,
    ILogger<GatewayPlatformStatusClient> logger
) : IPlatformStatusClient
{
    public async Task<PlatformStatus?> ReadAsync(CancellationToken ct)
    {
        var token = await tokens.GetTokenAsync(PlatformTenant.Id, ct);
        if (string.IsNullOrEmpty(token))
        {
            logger.LogWarning("Notification has no service token; ops alerts can't read the system status.");
            return null;
        }

        var messaging = await GetAsync<MessagingDto>("platform/system/messaging", token, ct);
        var jobs = await GetAsync<JobsDto>("platform/system/jobs", token, ct);
        if (messaging is null && jobs is null)
            return null;

        return new PlatformStatus(messaging?.Services ?? [], jobs is { Available: true } ? jobs.Jobs ?? [] : []);
    }

    private async Task<T?> GetAsync<T>(string path, string token, CancellationToken ct)
        where T : class
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, path);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using var response = await http.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode)
            {
                logger.LogWarning("The Gateway answered {Status} to {Path}.", (int)response.StatusCode, path);
                return null;
            }
            return await response.Content.ReadFromJsonAsync<T>(ct);
        }
        catch (Exception ex)
            when (ex is HttpRequestException or System.Text.Json.JsonException
                || ex is TaskCanceledException && !ct.IsCancellationRequested
            )
        {
            logger.LogWarning(ex, "The Gateway did not answer {Path}.", path);
            return null;
        }
    }

    private sealed record MessagingDto(IReadOnlyList<PlatformServiceMessaging>? Services);

    private sealed record JobsDto(bool Available, IReadOnlyList<JobRunSnapshot>? Jobs);
}
