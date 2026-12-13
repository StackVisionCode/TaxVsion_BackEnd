using BuildingBlocks.Results;
using TaxVision.PaymentClient.Application.Abstractions;
using TaxVision.PaymentClient.Domain.PaymentLinks;

namespace TaxVision.PaymentClient.Application.PaymentLinks;

/// <summary>PW-12: los intentos fallidos de todos los enlaces de una factura suman; un enlace nuevo no los reinicia.</summary>
public static class InvoiceAttemptLimit
{
    /// <summary>El enlace se canjea si su estado lo permite y su factura no agotó los intentos.</summary>
    public static async Task<Result> EnsureRedeemableAsync(
        IPaymentLinkRepository links,
        PaymentLink link,
        DateTime nowUtc,
        CancellationToken ct
    )
    {
        var redeemable = link.EnsureRedeemable(nowUtc);
        if (redeemable.IsFailure)
            return redeemable;

        return await IsSpentAsync(links, link.TenantId, link.Purpose.ExternalReferenceId, nowUtc, ct)
            ? Result.Failure(PaymentLink.RedemptionThrottledError)
            : Result.Success();
    }

    public static async Task<bool> IsSpentAsync(
        IPaymentLinkRepository links,
        Guid tenantId,
        string? externalReferenceId,
        DateTime nowUtc,
        CancellationToken ct
    ) =>
        externalReferenceId is not null
        && await links.CountFailedAttemptsForExternalReferenceAsync(
            tenantId,
            externalReferenceId,
            nowUtc - PaymentLinkAttemptPolicy.FailedAttemptsWindow,
            ct
        ) >= PaymentLinkAttemptPolicy.MaxRedemptionAttemptsPerLink;
}
