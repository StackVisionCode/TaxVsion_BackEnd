using BuildingBlocks.Results;

namespace TaxVision.PaymentApp.Application.Abstractions;

/// <summary>Lee en Stripe la tarjeta que dejó guardada una sesión de checkout ya pagada. Devuelve null si esa
/// sesión no guardó ninguna (pago único o método que no es tarjeta).</summary>
public interface IStripeCheckoutCardReader
{
    Task<Result<StripePaymentMethodWebhookData?>> ReadAsync(string checkoutSessionId, CancellationToken ct);
}
