using TaxVision.Billing.Domain.Invoices;
using TaxVision.Billing.Domain.ValueObjects;
using Xunit;

namespace TaxVision.Billing.Tests.Domain;

/// <summary>PW-13: un reembolso o una disputa en el proveedor de la oficina deja de contar como pagado en la factura.</summary>
public sealed class InvoiceProviderReversalTests
{
    private static readonly Guid TenantId = Guid.NewGuid();
    private static readonly DateTime Now = new(2026, 12, 11, 12, 0, 0, DateTimeKind.Utc);
    private const string PaymentRef = "5c3f8a0e-2a4b-4d36-9b8e-0e5b9d1f7a11";

    [Fact]
    public void A_full_refund_reopens_the_paid_invoice()
    {
        var invoice = PaidOnline(10_000);

        var result = invoice.ReverseProviderPayment(PaymentRef, 10_000, "Refunded at the provider.", Now.AddDays(1));

        Assert.True(result.Value);
        Assert.Equal(0, invoice.AmountPaid.AmountCents);
        Assert.Equal(10_000, invoice.AmountDue.AmountCents);
        Assert.Equal(InvoiceStatus.Issued, invoice.Status);
        Assert.Null(invoice.ReceiptNumber);
        Assert.All(invoice.Payments, payment => Assert.False(payment.IsActive));
        Assert.All(invoice.Payments, payment => Assert.True(payment.ReversedAtProvider));
    }

    [Fact]
    public void A_partial_refund_leaves_the_rest_paid_and_repeating_it_changes_nothing()
    {
        var invoice = PaidOnline(10_000);

        Assert.True(invoice.ReverseProviderPayment(PaymentRef, 4_000, "Refunded at the provider.", Now).Value);
        Assert.False(invoice.ReverseProviderPayment(PaymentRef, 4_000, "Refunded at the provider.", Now).Value);

        Assert.Equal(6_000, invoice.AmountPaid.AmountCents);
        Assert.Equal(4_000, invoice.AmountDue.AmountCents);
        Assert.Equal(InvoiceStatus.PartiallyPaid, invoice.Status);
        Assert.Equal(6_000, invoice.Payments.Where(p => p.IsActive).Sum(p => p.Amount.AmountCents));
    }

    [Fact]
    public void An_unknown_payment_is_not_reversed()
    {
        var invoice = PaidOnline(10_000);

        var result = invoice.ReverseProviderPayment(Guid.NewGuid().ToString(), 10_000, "Dispute.", Now);

        Assert.Equal("Billing.Invoice.PaymentNotFound", result.Error.Code);
        Assert.Equal(InvoiceStatus.Paid, invoice.Status);
    }

    private static Invoice PaidOnline(long totalCents)
    {
        var invoice = Invoice
            .CreateDraft(
                TenantId,
                Guid.NewGuid(),
                new CustomerSnapshot(Guid.NewGuid(), "Client", "client@example.com", null, null, null),
                "USD",
                [new DraftInvoiceLine("Tax preparation", 1, totalCents, 0)],
                null,
                Now
            )
            .Value;
        Assert.True(
            invoice.Issue(InvoiceNumber.Create("INV-2026-00001").Value, Now, Now.AddDays(30), Guid.NewGuid()).IsSuccess
        );
        Assert.True(
            invoice
                .ApplyPayment(
                    InvoicePaymentSource.Online,
                    PaymentRef,
                    Money.Create(totalCents, "USD").Value,
                    PaymentMethod.Online,
                    Now,
                    Guid.Empty
                )
                .IsSuccess
        );
        return invoice;
    }
}
