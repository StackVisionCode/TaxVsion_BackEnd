using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using TaxVision.Subscription.Application.Abstractions;
using TaxVision.Subscription.Infrastructure.ServiceAuth;

namespace TaxVision.Subscription.Infrastructure.PaymentApp;

/// <summary>Implementación de <see cref="ISavedCardClient"/> contra PaymentApp (M2M ServiceOnly). Es solo para mostrar:
/// un fallo deja la pantalla sin tarjeta, no la rompe.</summary>
internal sealed class PaymentAppSavedCardClient(
    HttpClient httpClient,
    ISubscriptionServiceTokenAcquirer tokenAcquirer,
    ILogger<PaymentAppSavedCardClient> logger
) : ISavedCardClient
{
    public async Task<SavedCard?> GetDefaultAsync(Guid tenantId, string providerCode, CancellationToken ct = default)
    {
        var token = await tokenAcquirer.GetTokenAsync(tenantId, ct);
        if (string.IsNullOrEmpty(token))
            return null;

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"internal/payment-methods?tenantId={tenantId}");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using var response = await httpClient.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode)
            {
                logger.LogWarning(
                    "PaymentApp saved methods returned {Status} for tenant {TenantId}.",
                    (int)response.StatusCode,
                    tenantId
                );
                return null;
            }

            var methods = await response.Content.ReadFromJsonAsync<List<SavedMethodDto>>(JsonSerializerOptions.Web, ct);
            // Sin mes de vencimiento no es una tarjeta (cuenta de PayPal).
            var card = methods?.FirstOrDefault(m =>
                m.IsDefault
                && m.ExpMonth is >= 1 and <= 12
                && string.Equals(m.ProviderCode, providerCode, StringComparison.OrdinalIgnoreCase)
            );
            return card is null ? null : new SavedCard(card.Brand, card.Last4, card.ExpMonth, card.ExpYear);
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException)
        {
            logger.LogWarning(ex, "PaymentApp saved methods call failed for tenant {TenantId}.", tenantId);
            return null;
        }
        catch (TaskCanceledException ex) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "PaymentApp saved methods call timed out for tenant {TenantId}.", tenantId);
            return null;
        }
    }

    private sealed record SavedMethodDto(
        string ProviderCode,
        string Brand,
        string Last4,
        int ExpMonth,
        int ExpYear,
        bool IsDefault
    );
}
