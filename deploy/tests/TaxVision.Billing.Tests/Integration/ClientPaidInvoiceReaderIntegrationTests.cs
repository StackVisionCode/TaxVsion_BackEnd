using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using TaxVision.Billing.Domain.Invoices;
using TaxVision.Billing.Domain.ValueObjects;
using TaxVision.Billing.Infrastructure.Persistence;
using TaxVision.Billing.Infrastructure.Persistence.Repositories;
using Xunit;

namespace TaxVision.Billing.Tests.Integration;

/// <summary>Oficina cerrada: cada cliente recibe solo sus facturas cobradas que tienen PDF, la más nueva primero.</summary>
[Collection(BillingTestDatabase.Collection)]
public sealed class ClientPaidInvoiceReaderIntegrationTests(BillingTestDatabase database) : IAsyncLifetime
{
    private readonly Guid _tenantId = Guid.NewGuid();
    private readonly Guid _customerId = Guid.NewGuid();

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        await using var db = NewContext();
        await db.Invoices.IgnoreQueryFilters().Where(i => i.TenantId == _tenantId).ExecuteDeleteAsync();
    }

    [Fact]
    public async Task Lists_only_the_paid_invoices_of_the_client_with_their_current_pdf()
    {
        var older = Paid("INV-2026-92001", _customerId, DateTime.UtcNow.AddDays(-2));
        var partial = Issued("INV-2026-92002", _customerId);
        Pay(partial, 10_000, DateTime.UtcNow.AddDays(-1));
        var unpaid = Issued("INV-2026-92003", _customerId);
        var foreign = Paid("INV-2026-92004", Guid.NewGuid(), DateTime.UtcNow);
        var withoutPdf = Issued("INV-2026-92005", _customerId, withPdf: false);
        Pay(withoutPdf, 35_000, DateTime.UtcNow);
        await using (var db = NewContext())
        {
            db.Invoices.AddRange(older, partial, unpaid, foreign, withoutPdf);
            await db.SaveChangesAsync();
        }

        await using var read = NewContext();
        var rows = await new ClientPaidInvoiceReader(read).ListAsync(_tenantId, _customerId);

        Assert.Equal([partial.Id, older.Id], rows.Select(r => r.InvoiceId));
        Assert.Equal(older.PaidPdfFileId ?? older.PdfFileId, rows[1].FileId);
        Assert.Equal("INV-2026-92001", rows[1].InvoiceNumber);
        Assert.Equal(35_000, rows[1].TotalCents);
        Assert.Equal("USD", rows[1].Currency);
    }

    private Invoice Paid(string number, Guid customerId, DateTime paidAtUtc)
    {
        var invoice = Issued(number, customerId);
        Pay(invoice, 35_000, paidAtUtc);
        return invoice;
    }

    private static void Pay(Invoice invoice, long cents, DateTime paidAtUtc) =>
        Assert.True(
            invoice
                .ApplyPayment(
                    InvoicePaymentSource.Manual,
                    Guid.NewGuid().ToString(),
                    Money.Create(cents, "USD").Value,
                    PaymentMethod.Cash,
                    paidAtUtc,
                    Guid.NewGuid()
                )
                .IsSuccess
        );

    private Invoice Issued(string number, Guid customerId, bool withPdf = true)
    {
        var invoice = Invoice
            .CreateDraft(
                _tenantId,
                Guid.NewGuid(),
                new CustomerSnapshot(customerId, "Client", "client@example.com", null, null, null),
                "USD",
                [new DraftInvoiceLine("Tax prep", 1, 35_000, 0, null)],
                null,
                DateTime.UtcNow
            )
            .Value;
        Assert.True(
            invoice
                .Issue(InvoiceNumber.Create(number).Value, DateTime.UtcNow, DateTime.UtcNow.AddDays(30), Guid.NewGuid())
                .IsSuccess
        );
        if (withPdf)
            invoice.AttachPdf(Guid.NewGuid(), null, DateTime.UtcNow);
        return invoice;
    }

    private BillingDbContext NewContext() =>
        new(
            new DbContextOptionsBuilder<BillingDbContext>().UseSqlServer(database.ConnectionString).Options,
            new FixedTenant(_tenantId)
        );

    private sealed class FixedTenant(Guid tenantId) : ITenantContext
    {
        public Guid TenantId => tenantId;
        public bool HasTenant => true;

        public void SetTenant(Guid id) { }
    }
}
