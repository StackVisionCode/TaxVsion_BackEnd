using BuildingBlocks.Results;
using TaxVision.PaymentClient.Application.Abstractions;
using TaxVision.PaymentClient.Application.Abstractions.Payments;
using TaxVision.PaymentClient.Domain.PaymentLinks;
using TaxVision.PaymentClient.Domain.ValueObjects;

namespace TaxVision.PaymentClient.Application.PaymentLinks.Queries;

/// <summary>
/// Público, sin JWT — el token del path es la única prueba de posesión. Si el link no es válido
/// (no existe, vencido, usado, revocado) devuelve el MISMO error <c>PaymentLink.NotFound</c> — nunca
/// se distingue el motivo (anti side-channel). Fase 2B: ya NO asume Stripe — presenta la lista de
/// métodos que el tenant tiene ACTIVOS y que además tienen adapter registrado (se pueden cobrar). Un
/// link válido sin métodos configurados devuelve 200 con la lista vacía (estado legítimo).
/// </summary>
public static class GetPaymentLinkByTokenHandler
{
    public static async Task<Result<PaymentLinkCheckoutResponse>> Handle(
        GetPaymentLinkByTokenQuery query,
        IPaymentLinkRepository links,
        IPayableReferenceRepository payables,
        ITenantPaymentConfigRepository configs,
        IPaymentAdapterFactory adapters,
        ITenantRegistry tenants,
        IOfficePaymentAvailability offices,
        CancellationToken ct
    )
    {
        var notFound = new Error("PaymentLink.NotFound", "PaymentLink does not exist.");

        var link = await links.GetByTokenAsync(query.LinkToken, ct);
        if (link is null || !link.IsRedeemable(DateTime.UtcNow))
            return Result.Failure<PaymentLinkCheckoutResponse>(notFound);

        var tenant = await tenants.GetByIdAsync(link.TenantId, ct);
        if (tenant is null)
            return Result.Failure<PaymentLinkCheckoutResponse>(notFound);

        // GAP-45: el checkout de una oficina que no puede cobrar no se abre; error genérico.
        if (!await offices.AcceptsPaymentsAsync(link.TenantId, ct))
            return Result.Failure<PaymentLinkCheckoutResponse>(PaymentLink.OfficeUnavailableError);

        // Etiqueta legible (número de factura) para el checkout: viene del PayableReference que respalda
        // el link de factura. Un link suelto (no factura) no tiene payable → sin etiqueta (null).
        string? purposeDescription = null;
        if (link.Purpose.Kind == PaymentPurposeKind.InvoicePayment)
        {
            var payable = await payables.GetByExternalReferenceAsync(
                link.TenantId,
                PaymentPurposeKind.InvoicePayment,
                link.Purpose.ExternalReferenceId,
                ct
            );
            // Defensa en profundidad: si el payable está revocado (factura anulada), el link no debe pagar.
            if (payable is { IsRevoked: true })
                return Result.Failure<PaymentLinkCheckoutResponse>(notFound);
            purposeDescription = payable?.Description;
        }

        // Varios activos a la vez: el cliente elige uno. Orden estable y nombre visible del adaptador.
        var active = await configs.GetActiveByTenantAsync(link.TenantId, ct);
        var methods = active
            .OrderBy(c => c.ProviderCode)
            .Select(c => (Config: c, Descriptor: adapters.FindDescriptor(c.ProviderCode)))
            .Where(m => m.Descriptor is not null)
            .Select(m => new CheckoutPaymentMethod(
                m.Config.ProviderCode.ToString(),
                m.Descriptor!.DisplayName,
                m.Config.StatementDescriptor.Value,
                m.Config.PublishableKey,
                m.Config.ApiBaseUrl,
                m.Descriptor.PayerMethod.ToString(),
                m.Descriptor.PayerLabel ?? m.Descriptor.DisplayName
            ))
            .ToList();

        return Result.Success(
            new PaymentLinkCheckoutResponse(
                link.Amount.AmountCents,
                link.Amount.Currency,
                link.Purpose.Kind.ToString(),
                link.Purpose.ExternalReferenceId,
                tenant.CustomerFacingName,
                methods,
                purposeDescription,
                tenant.SubDomain
            )
        );
    }
}
