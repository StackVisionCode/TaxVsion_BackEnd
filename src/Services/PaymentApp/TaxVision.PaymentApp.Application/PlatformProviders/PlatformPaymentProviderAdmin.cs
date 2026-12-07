using BuildingBlocks.Results;
using TaxVision.PaymentApp.Domain.PlatformProviders;
using TaxVision.PaymentApp.Domain.ValueObjects;

namespace TaxVision.PaymentApp.Application.PlatformProviders;

/// <summary>Lo que ve la consola: nunca un secreto, solo si está guardado y sus últimos 4.</summary>
public sealed record PlatformPaymentProviderAdminResponse(
    string Code,
    bool Configured,
    string? Mode,
    long CredentialsVersion,
    DateTime? UpdatedAtUtc,
    Guid? UpdatedByUserId,
    bool EncryptionAvailable,
    string? WebhookPath,
    IReadOnlyList<PlatformProviderFieldResponse> Fields
);

public sealed record PlatformProviderFieldResponse(
    string Name,
    bool IsSecret,
    bool Required,
    bool Configured,
    string? Value,
    string? Hint,
    bool Rotates,
    DateTime? PreviousValidUntilUtc
);

public static class PlatformPaymentProviderAdminErrors
{
    public static readonly Error EncryptionKeyMissing = new(
        "PlatformProvider.EncryptionKeyMissing",
        "Provider credentials can't be stored until the encryption key is configured on the server."
    );

    public static readonly Error ProviderUnreachable = new(
        "PlatformProvider.Unreachable",
        "The provider couldn't be reached to check the credentials. Nothing was saved; try again."
    );

    public static Error CredentialsRejected(string? field) =>
        new(
            "PlatformProvider.CredentialsRejected",
            field is null
                ? "The provider rejected these credentials. Nothing was saved."
                : $"The provider rejected the value of '{field}'. Nothing was saved."
        );
}

public static class PlatformPaymentProviderAdminMapping
{
    public static PlatformPaymentProviderAdminResponse ToResponse(
        PlatformPaymentProviderDefinition definition,
        PlatformPaymentProvider? provider,
        bool encryptionAvailable,
        DateTime nowUtc
    ) =>
        new(
            definition.Code.ToString(),
            provider is not null,
            provider?.Mode.ToString(),
            provider?.CredentialsVersion ?? 0,
            provider?.UpdatedAtUtc,
            provider?.UpdatedByUserId,
            encryptionAvailable,
            WebhookPathOf(definition.Code),
            definition
                .Fields.Select(field =>
                {
                    var stored = provider?.Field(field.Name);
                    return new PlatformProviderFieldResponse(
                        field.Name,
                        field.IsSecret,
                        field.Required,
                        stored is not null,
                        field.IsSecret ? null : stored?.Value,
                        field.IsSecret ? stored?.Hint : null,
                        field.Rotates,
                        stored?.PreviousIsValidAt(nowUtc) == true ? stored.PreviousValidUntilUtc : null
                    );
                })
                .ToList()
        );

    // Rutas fijas de los controllers de webhook; Intellipay no tiene.
    private static string? WebhookPathOf(PaymentProviderCode code) =>
        code switch
        {
            PaymentProviderCode.Stripe => "/payments-app/webhooks/stripe",
            PaymentProviderCode.PayPal => "/payments-app/webhooks/paypal",
            _ => null,
        };
}
