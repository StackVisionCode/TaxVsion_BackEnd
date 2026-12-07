using BuildingBlocks.Results;
using TaxVision.Sms.Application.Abstractions;
using TaxVision.Sms.Application.Providers;

namespace TaxVision.Sms.Application.Webhooks;

/// <summary>
/// Firma con el secreto actual y, durante las 24 h de rotación, con el anterior. Si ninguno vale, responde el primero.
/// </summary>
public static class SmsWebhookSignature
{
    public static Result<SmsSignatureCheck> Verify(
        ISmsProvider provider,
        ISmsWebhookSecrets secrets,
        string code,
        string rawPayload,
        string signatureHeader,
        string requestUrl
    )
    {
        var current = provider.VerifySignature(
            rawPayload,
            signatureHeader,
            secrets.GetSecret(code) ?? string.Empty,
            requestUrl
        );
        if (current.IsSuccess && current.Value.IsValid)
            return current;
        if (secrets.GetPreviousSecret(code) is not { Length: > 0 } previous)
            return current;

        var rotated = provider.VerifySignature(rawPayload, signatureHeader, previous, requestUrl);
        return rotated.IsSuccess && rotated.Value.IsValid ? rotated : current;
    }
}
