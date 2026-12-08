using BuildingBlocks.Messaging.BillingIntegrationEvents;
using BuildingBlocks.Messaging.DocumentsIntegrationEvents;
using BuildingBlocks.Results;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TaxVision.Billing.Application.Abstractions;
using TaxVision.Billing.Application.Invoices.EnsureInvoicePaymentLink;
using TaxVision.Billing.Application.Invoices.GetInvoice;
using TaxVision.Billing.Application.Invoices.IntegrationEvents;
using TaxVision.Billing.Application.Invoices.RetryInvoicePdf;
using TaxVision.Billing.Application.Invoices.SendInvoiceToCustomer;
using TaxVision.Billing.Domain.Invoices;
using TaxVision.Billing.Domain.ValueObjects;
using TaxVision.Billing.Tests.Fakes;
using Xunit;

namespace TaxVision.Billing.Tests.Invoices;

/// <summary>Un PDF que falla se ve y se puede volver a pedir; un PDF de un saldo anterior no viaja en el correo.</summary>
public sealed class InvoicePdfFailureTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly Guid Actor = Guid.NewGuid();
    private static readonly DateTime Now = DateTime.UtcNow;

    [Fact]
    public async Task A_failure_of_the_current_pdf_is_shown_until_the_pdf_arrives()
    {
        var invoice = Issued();
        Assert.Equal(InvoicePdfStatuses.Preparing, InvoicePdfStatuses.Of(invoice));

        await FailAsync(invoice, invoice.PdfGenerationKey());
        Assert.Equal(InvoicePdfStatuses.Failed, InvoicePdfStatuses.Of(invoice));

        invoice.AttachPdf(Guid.NewGuid(), invoice.PdfGenerationKey(), Now);
        Assert.Equal(InvoicePdfStatuses.Ready, InvoicePdfStatuses.Of(invoice));
    }

    [Fact]
    public async Task A_failure_of_an_older_version_is_ignored()
    {
        var invoice = Issued();
        var older = invoice.PdfGenerationKey();
        Pay(invoice, 4000);

        await FailAsync(invoice, older);

        Assert.Null(invoice.PdfFailedAtUtc);
    }

    [Fact]
    public async Task A_failure_without_key_only_counts_when_there_is_no_pdf()
    {
        var withPdf = Issued();
        withPdf.AttachPdf(Guid.NewGuid(), withPdf.PdfGenerationKey(), Now);
        var withoutPdf = Issued();

        await FailAsync(withPdf, key: null);
        await FailAsync(withoutPdf, key: null);

        Assert.Null(withPdf.PdfFailedAtUtc);
        Assert.NotNull(withoutPdf.PdfFailedAtUtc);
    }

    [Fact]
    public async Task The_failure_of_another_owner_is_ignored()
    {
        var invoice = Issued();

        await FailAsync(invoice, invoice.PdfGenerationKey(), ownerType: "Customer");

        Assert.Null(invoice.PdfFailedAtUtc);
    }

    [Fact]
    public async Task Retrying_asks_for_the_pdf_once()
    {
        var invoice = Issued();
        await FailAsync(invoice, invoice.PdfGenerationKey());
        var bus = new FakeMessageBus();

        Assert.True((await RetryAsync(invoice, bus)).IsSuccess);
        Assert.True((await RetryAsync(invoice, bus)).IsSuccess);

        Assert.Equal(new EnsureInvoicePaymentLinkCommand(Tenant, invoice.Id), Assert.Single(bus.Published));
        Assert.Equal(InvoicePdfStatuses.Preparing, InvoicePdfStatuses.Of(invoice));
    }

    [Fact]
    public async Task The_email_leaves_out_a_pdf_that_shows_an_older_balance()
    {
        var invoice = Issued();
        invoice.AttachPdf(Guid.NewGuid(), invoice.PdfGenerationKey(), Now);
        Pay(invoice, 4000);

        Assert.Null((await SendAsync(invoice)).PdfFileId);

        var current = Guid.NewGuid();
        invoice.AttachPdf(current, invoice.PdfGenerationKey(), Now);
        Assert.Equal(current, (await SendAsync(invoice)).PdfFileId);
    }

    [Fact]
    public async Task A_new_payment_link_does_not_make_the_pdf_old()
    {
        var invoice = Issued();
        var pdf = Guid.NewGuid();
        invoice.AttachPdf(pdf, invoice.PdfGenerationKey(), Now);
        invoice.AttachPaymentLink(Guid.NewGuid(), "https://office.example.com/pay", Now);

        Assert.Equal(pdf, (await SendAsync(invoice)).PdfFileId);
    }

    [Fact]
    public async Task A_pdf_attached_before_keys_were_kept_is_still_sent()
    {
        var invoice = Issued();
        var pdf = Guid.NewGuid();
        invoice.AttachPdf(pdf, generationKey: null, Now);

        Assert.Equal(pdf, (await SendAsync(invoice)).PdfFileId);
    }

    private static Invoice Issued()
    {
        var invoice = Invoice
            .CreateDraft(
                Tenant,
                Actor,
                new CustomerSnapshot(Guid.NewGuid(), "Client", "client@example.com", null, null, null),
                "USD",
                [new DraftInvoiceLine("Tax prep", 1, 10000, 0)],
                null,
                Now
            )
            .Value;
        Assert.True(invoice.Issue(InvoiceNumber.Create("INV-2026-00078").Value, Now, Now.AddDays(30), Actor).IsSuccess);
        return invoice;
    }

    private static void Pay(Invoice invoice, long cents) =>
        Assert.True(
            invoice
                .ApplyPayment(
                    InvoicePaymentSource.Manual,
                    Guid.NewGuid().ToString("N"),
                    Money.Create(cents, "USD").Value,
                    PaymentMethod.Cash,
                    Now,
                    Actor
                )
                .IsSuccess
        );

    private static Task FailAsync(Invoice invoice, string? key, string ownerType = "Invoice") =>
        DocumentGenerationFailedConsumer.Handle(
            new DocumentGenerationFailedIntegrationEvent
            {
                TenantId = Tenant,
                GenerationId = Guid.NewGuid(),
                OwnerType = ownerType,
                OwnerId = invoice.Id,
                ErrorCode = "StorageQuota.Exceeded",
                IdempotencyKey = key,
            },
            new InMemoryInvoiceRepository(invoice),
            new CountingUnitOfWork(),
            new NoopCorrelationContext(),
            TimeProvider.System,
            NullLogger<Invoice>.Instance,
            CancellationToken.None
        );

    private static Task<Result> RetryAsync(Invoice invoice, FakeMessageBus bus) =>
        RetryInvoicePdfHandler.Handle(
            new RetryInvoicePdfCommand(Tenant, invoice.Id, Actor, CanViewAll: true),
            new InMemoryInvoiceRepository(invoice),
            Options.Create(new BillingVisibilityOptions { Enabled = true }),
            new CountingUnitOfWork(),
            bus,
            TimeProvider.System,
            CancellationToken.None
        );

    private static async Task<InvoiceSentToCustomerIntegrationEvent> SendAsync(Invoice invoice)
    {
        var bus = new FakeMessageBus();
        var result = await SendInvoiceToCustomerHandler.Handle(
            new SendInvoiceToCustomerCommand(Tenant, invoice.Id, Actor, CanViewAll: true),
            new InMemoryInvoiceRepository(invoice),
            Options.Create(new BillingVisibilityOptions { Enabled = true }),
            new NoopCorrelationContext(),
            bus,
            CancellationToken.None
        );
        Assert.True(result.IsSuccess);
        return Assert.IsType<InvoiceSentToCustomerIntegrationEvent>(Assert.Single(bus.Published));
    }
}
