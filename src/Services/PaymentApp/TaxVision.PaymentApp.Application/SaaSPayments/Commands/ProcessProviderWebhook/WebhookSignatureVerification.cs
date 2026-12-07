using BuildingBlocks.Results;
using TaxVision.PaymentApp.Application.Abstractions.Payments;
using TaxVision.PaymentApp.Domain.ValueObjects;

namespace TaxVision.PaymentApp.Application.SaaSPayments.Commands.ProcessProviderWebhook;

/// <summary>
/// Verifica la firma con el secreto actual y, solo si falla, con el anterior que sigue vigente tras una rotación. Si
/// ninguno sirve devuelve el error del actual, igual que antes de la rotación.
/// </summary>
public static class WebhookSignatureVerification
{
    public static async Task<Result<WebhookVerificationResult>> VerifyAsync(
        Func<ProviderWebhookVerificationRequest, Task<Result<WebhookVerificationResult>>> verify,
        string rawPayload,
        IReadOnlyDictionary<string, string> headers,
        IProviderWebhookSecrets secrets,
        PaymentProviderCode provider
    )
    {
        var result = await verify(
            new ProviderWebhookVerificationRequest(
                rawPayload,
                headers,
                secrets.GetWebhookSecret(provider),
                secrets.GetWebhookId(provider)
            )
        );
        if (result.IsSuccess)
            return result;

        foreach (var previous in secrets.GetPreviousWebhookCredentials(provider))
        {
            var retry = await verify(
                new ProviderWebhookVerificationRequest(rawPayload, headers, previous.SigningSecret, previous.WebhookId)
            );
            if (retry.IsSuccess)
                return retry;
        }

        return result;
    }
}
