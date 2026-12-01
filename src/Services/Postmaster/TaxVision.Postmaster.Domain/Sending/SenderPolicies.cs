using TaxVision.Postmaster.Domain.Providers;

namespace TaxVision.Postmaster.Domain.Sending;

/// <summary>Lectura de la política del pedido, con la compatibilidad de 03 §8.2.</summary>
public static class SenderPolicies
{
    /// <summary>
    /// La política del pedido manda. Sin ella (pedido antiguo) se deduce del scope: <c>System</c> → <c>SystemOnly</c>,
    /// <c>TenantPreferred</c> → <c>OfficePreferred</c>, <c>TenantMailbox</c> → <c>OfficeOnly</c>. Un valor desconocido
    /// vale <c>SystemOnly</c>, la misma regla prudente que un carril desconocido.
    /// </summary>
    public static SenderPolicy FromRequest(string? requested, ProviderScope requestedScope)
    {
        if (string.IsNullOrWhiteSpace(requested))
            return requestedScope switch
            {
                ProviderScope.TenantPreferred => SenderPolicy.OfficePreferred,
                ProviderScope.TenantMailbox => SenderPolicy.OfficeOnly,
                _ => SenderPolicy.SystemOnly,
            };
        return Enum.TryParse<SenderPolicy>(requested.Trim(), ignoreCase: true, out var policy) && Enum.IsDefined(policy)
            ? policy
            : SenderPolicy.SystemOnly;
    }
}
