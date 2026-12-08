using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using Microsoft.Extensions.Options;
using TaxVision.Billing.Application.Abstractions;
using TaxVision.Billing.Application.Invoices.EnsureInvoicePaymentLink;
using Wolverine;

namespace TaxVision.Billing.Application.Invoices.RetryInvoicePdf;

/// <summary>La oficina vuelve a pedir un PDF que falló. Idempotente: sin fallo anotado no pide nada.</summary>
public sealed record RetryInvoicePdfCommand(Guid TenantId, Guid InvoiceId, Guid ActorUserId, bool CanViewAll);

public static class RetryInvoicePdfHandler
{
    public static async Task<Result> Handle(
        RetryInvoicePdfCommand command,
        IInvoiceRepository invoices,
        IOptions<BillingVisibilityOptions> visibility,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        TimeProvider clock,
        CancellationToken ct
    )
    {
        // Misma visibilidad por asignación que el resto de escrituras sobre la factura.
        var assignedTo = visibility.Value.Enabled && !command.CanViewAll ? command.ActorUserId : (Guid?)null;
        var invoice = await invoices.GetByIdAsync(command.TenantId, command.InvoiceId, ct, assignedTo);
        if (invoice is null)
            return Result.Failure(new Error("Billing.Invoice.NotFound", "Invoice does not exist."));
        if (!invoice.RetryFailedPdf(clock.GetUtcNow().UtcDateTime))
            return Result.Success();

        await unitOfWork.SaveChangesAsync(ct);
        // El mismo camino de la emisión: enlace de cobro y, encadenado, el PDF.
        bus.TenantId = command.TenantId.ToString();
        await bus.PublishAsync(new EnsureInvoicePaymentLinkCommand(command.TenantId, command.InvoiceId));
        return Result.Success();
    }
}
