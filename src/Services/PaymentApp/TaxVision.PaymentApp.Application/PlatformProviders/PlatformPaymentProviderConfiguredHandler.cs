using TaxVision.PaymentApp.Application.Abstractions.Payments;
using TaxVision.PaymentApp.Domain.PlatformProviders;

namespace TaxVision.PaymentApp.Application.PlatformProviders;

/// <summary>Tras el commit, esta réplica vuelve a leer las credenciales; las demás lo hacen en su recarga periódica.</summary>
public static class PlatformPaymentProviderConfiguredHandler
{
    public static Task Handle(
        PlatformPaymentProviderConfigured configured,
        IPlatformProviderSettingsReloader reloader,
        CancellationToken ct
    ) => reloader.ReloadAsync(ct);
}
