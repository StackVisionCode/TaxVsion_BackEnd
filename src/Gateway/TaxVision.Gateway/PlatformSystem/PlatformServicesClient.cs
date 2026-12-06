using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using BuildingBlocks.Infrastructure.Security;
using BuildingBlocks.Platform.Ops;
using BuildingBlocks.Tenancy;

namespace TaxVision.Gateway.PlatformSystem;

/// <summary>Llamadas del Gateway a cada servicio. Un servicio caído o lento se informa; nunca tumba la respuesta.</summary>
public sealed class PlatformServicesClient(
    IHttpClientFactory httpClients,
    IServiceTokenAcquirer tokens,
    ILogger<PlatformServicesClient> logger
)
{
    public const string HttpClientName = "platform-system-services";

    public async Task<ServiceHealth> GetHealthAsync(string service, Uri address, CancellationToken ct)
    {
        var watch = Stopwatch.StartNew();
        try
        {
            using var response = await Client().GetAsync(new Uri(address, "health/ready"), ct);
            return new ServiceHealth(
                service,
                response.IsSuccessStatusCode ? ServiceHealthState.Healthy : ServiceHealthState.Unhealthy,
                (int)response.StatusCode,
                watch.ElapsedMilliseconds
            );
        }
        catch (Exception ex) when (IsTransport(ex, ct))
        {
            return new ServiceHealth(service, ServiceHealthState.Unreachable, null, watch.ElapsedMilliseconds);
        }
    }

    public async Task<ServiceMessaging> GetMessagingAsync(string service, Uri address, CancellationToken ct)
    {
        var token = await tokens.GetTokenAsync(PlatformTenant.Id, ct);
        if (string.IsNullOrEmpty(token))
            return new ServiceMessaging(service, ServiceMessagingState.Unavailable, null);

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(address, PlatformOpsRoutes.Messaging));
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using var response = await Client().SendAsync(request, ct);
            if (response.StatusCode == HttpStatusCode.NotFound)
                return new ServiceMessaging(service, ServiceMessagingState.NotEnabled, null);
            if (!response.IsSuccessStatusCode)
            {
                logger.LogWarning(
                    "{Service} answered {Status} to the messaging status.",
                    service,
                    (int)response.StatusCode
                );
                return new ServiceMessaging(service, ServiceMessagingState.Unavailable, null);
            }

            var status = await response.Content.ReadFromJsonAsync<MessagingStatusResponse>(ct);
            return new ServiceMessaging(service, ServiceMessagingState.Ok, status);
        }
        catch (Exception ex) when (IsTransport(ex, ct) || ex is System.Text.Json.JsonException)
        {
            logger.LogWarning(ex, "{Service} did not return its messaging status.", service);
            return new ServiceMessaging(service, ServiceMessagingState.Unavailable, null);
        }
    }

    /// <summary>Reenvía el reintento/descarte al servicio dueño. Devuelve su código y su cuerpo tal cual.</summary>
    public async Task<(int Status, string Body)> ActOnDeadLetterAsync(
        Uri address,
        Guid id,
        string action,
        DeadLetterActionRequest request,
        CancellationToken ct
    )
    {
        var token = await tokens.GetTokenAsync(PlatformTenant.Id, ct);
        if (string.IsNullOrEmpty(token))
            return (StatusCodes.Status503ServiceUnavailable, string.Empty);

        try
        {
            using var message = new HttpRequestMessage(
                HttpMethod.Post,
                new Uri(address, PlatformOpsRoutes.DeadLetterAction(id, action))
            )
            {
                Content = JsonContent.Create(request),
            };
            message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using var response = await Client().SendAsync(message, ct);
            return ((int)response.StatusCode, await response.Content.ReadAsStringAsync(ct));
        }
        catch (Exception ex) when (IsTransport(ex, ct))
        {
            logger.LogWarning(ex, "The dead-letter {Action} could not reach the service.", action);
            return (StatusCodes.Status502BadGateway, string.Empty);
        }
    }

    private HttpClient Client() => httpClients.CreateClient(HttpClientName);

    private static bool IsTransport(Exception ex, CancellationToken ct) =>
        ex is HttpRequestException || (ex is TaskCanceledException && !ct.IsCancellationRequested);
}
