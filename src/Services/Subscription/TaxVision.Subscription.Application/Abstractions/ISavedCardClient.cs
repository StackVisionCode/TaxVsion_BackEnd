namespace TaxVision.Subscription.Application.Abstractions;

/// <summary>Tarjeta guardada, enmascarada. Nunca la referencia del proveedor.</summary>
public sealed record SavedCard(string Brand, string Last4, int ExpMonth, int ExpYear);

/// <summary>Cliente M2M contra PaymentApp (<c>GET internal/payment-methods</c>): la tarjeta con la que se cobra.</summary>
public interface ISavedCardClient
{
    /// <summary>La tarjeta por defecto de ese proveedor; null si no hay o si PaymentApp no contesta.</summary>
    Task<SavedCard?> GetDefaultAsync(Guid tenantId, string providerCode, CancellationToken ct = default);
}
