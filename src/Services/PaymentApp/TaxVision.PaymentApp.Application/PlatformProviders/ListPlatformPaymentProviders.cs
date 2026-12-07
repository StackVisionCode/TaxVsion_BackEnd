using BuildingBlocks.Results;
using TaxVision.PaymentApp.Application.Abstractions;
using TaxVision.PaymentApp.Application.Abstractions.Payments;
using TaxVision.PaymentApp.Domain.PlatformProviders;

namespace TaxVision.PaymentApp.Application.PlatformProviders;

public sealed record ListPlatformPaymentProvidersQuery;

public static class ListPlatformPaymentProvidersHandler
{
    public static async Task<Result<IReadOnlyList<PlatformPaymentProviderAdminResponse>>> Handle(
        ListPlatformPaymentProvidersQuery query,
        IPlatformPaymentProviderRepository providers,
        IPlatformProviderSecretCipher cipher,
        TimeProvider time,
        CancellationToken ct
    )
    {
        var stored = await providers.ListAsync(ct);
        var now = time.GetUtcNow().UtcDateTime;
        IReadOnlyList<PlatformPaymentProviderAdminResponse> response = PlatformPaymentProviderDefinitions
            .All.Select(definition =>
                PlatformPaymentProviderAdminMapping.ToResponse(
                    definition,
                    stored.FirstOrDefault(provider => provider.Code == definition.Code),
                    cipher.IsAvailable,
                    now
                )
            )
            .ToList();
        return Result.Success(response);
    }
}
