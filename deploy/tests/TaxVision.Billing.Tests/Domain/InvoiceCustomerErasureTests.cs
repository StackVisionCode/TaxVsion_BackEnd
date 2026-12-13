using BuildingBlocks.Messaging.CustomerIntegrationEvents;
using TaxVision.Billing.Domain.Invoices;
using TaxVision.Billing.Domain.ValueObjects;
using Xunit;

namespace TaxVision.Billing.Tests.Domain;

/// <summary>PB-07: al borrar el cliente, el texto libre de la factura deja de nombrarlo; importes, número y fechas quedan.</summary>
public sealed class InvoiceCustomerErasureTests
{
    private static readonly Guid TenantId = Guid.NewGuid();
    private static readonly Guid ActorUserId = Guid.NewGuid();
    private static readonly DateTime Now = new(2026, 12, 10, 12, 0, 0, DateTimeKind.Utc);
    private const string Erased = CustomerErasureAcknowledgement.ErasedDisplayName;

    [Fact]
    public void Erasing_the_customer_clears_notes_reasons_and_the_name_in_the_lines()
    {
        var invoice = PaidThenVoided();

        Assert.True(invoice.EraseCustomerData(Erased));

        Assert.Null(invoice.Notes);
        Assert.Null(invoice.Summary);
        Assert.Null(invoice.VoidReason);
        Assert.All(invoice.StatusChanges, s => Assert.Null(s.Reason));
        Assert.All(invoice.Payments, p => Assert.Null(p.ReversalReason));
        var line = Assert.Single(invoice.Lines);
        Assert.Equal($"2025 tax return for {Erased} ()", line.Description);
        Assert.Equal(12_500, invoice.Total.AmountCents);
        Assert.Equal("INV-2026-00077", invoice.InvoiceNumber);
        Assert.NotNull(invoice.VoidedAtUtc);
    }

    [Fact]
    public void A_line_that_does_not_name_the_customer_is_kept_as_is()
    {
        var invoice = Draft("Bookkeeping, monthly");

        invoice.EraseCustomerData(Erased);

        Assert.Equal("Bookkeeping, monthly", Assert.Single(invoice.Lines).Description);
    }

    [Fact]
    public void Erasing_twice_changes_nothing_the_second_time()
    {
        var invoice = PaidThenVoided();
        invoice.EraseCustomerData(Erased);

        Assert.False(invoice.EraseCustomerData(Erased));
    }

    private static Invoice PaidThenVoided()
    {
        var invoice = Draft("2025 tax return for Jane Doe (jane@example.com)");
        Assert.True(
            invoice.Issue(InvoiceNumber.Create("INV-2026-00077").Value, Now, Now.AddDays(30), ActorUserId).IsSuccess
        );
        Assert.True(
            invoice
                .ApplyPayment(
                    InvoicePaymentSource.Manual,
                    "cash-1",
                    Money.Create(12_500, "USD").Value,
                    PaymentMethod.Cash,
                    Now,
                    ActorUserId
                )
                .IsSuccess
        );
        Assert.True(
            invoice.OverrideStatus(InvoiceStatus.Issued, "Jane Doe asked for a refund", Now, ActorUserId).IsSuccess
        );
        Assert.True(invoice.Void("Jane Doe moved away", Now, ActorUserId).IsSuccess);
        return invoice;
    }

    private static Invoice Draft(string line) =>
        Invoice
            .CreateDraft(
                TenantId,
                ActorUserId,
                new CustomerSnapshot(Guid.NewGuid(), "Jane Doe", "jane@example.com", "+15555550100", null, null),
                "USD",
                [new DraftInvoiceLine(line, 1, 12_500, 0)],
                "Call Jane at +15555550100",
                Now
            )
            .Value;
}
