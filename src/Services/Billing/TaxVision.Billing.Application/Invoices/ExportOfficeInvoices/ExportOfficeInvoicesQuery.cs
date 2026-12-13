using System.Globalization;
using BuildingBlocks.Common;
using BuildingBlocks.Results;
using Microsoft.Extensions.Logging;
using TaxVision.Billing.Domain.Invoices;
using static BuildingBlocks.Common.OfficeExportCells;

namespace TaxVision.Billing.Application.Invoices.ExportOfficeInvoices;

/// <summary>
/// CP-08 (D-45): todas las facturas de la oficina del token, con sus líneas y pagos, para el TenantAdmin (también con
/// la oficina cerrada o bloqueada). Sin el identificador fiscal del cliente.
/// </summary>
public sealed record ExportOfficeInvoicesQuery(Guid TenantId, Guid RequestedByUserId, string CorrelationId);

/// <summary>Lectura paginada de las facturas de una oficina, sin filtro de asignación.</summary>
public interface IInvoiceOfficeExportReader
{
    Task<int> CountAsync(Guid tenantId, CancellationToken ct = default);

    /// <summary>Página de facturas con líneas y pagos, en orden de creación.</summary>
    Task<IReadOnlyList<Invoice>> ReadPageAsync(
        Guid tenantId,
        int pageIndex,
        int pageSize,
        CancellationToken ct = default
    );
}

public static class OfficeInvoicesExportErrors
{
    public static readonly Error TooLarge = new(
        "Export.TooLarge",
        "The office has more invoices than one export can hold. Contact support to get the full export."
    );
}

public static class ExportOfficeInvoicesHandler
{
    public const int MaxInvoices = 100_000;
    public const int PageSize = 500;

    public static readonly IReadOnlyList<string> InvoiceHeaders =
    [
        "Invoice ID",
        "Invoice number",
        "Status",
        "Customer ID",
        "Customer",
        "Customer email",
        "Customer phone",
        "Issue date",
        "Due date",
        "Currency",
        "Subtotal",
        "Discount",
        "Tax",
        "Total",
        "Paid",
        "Due",
        "Paid at (UTC)",
        "Payment method",
        "Receipt number",
        "PO number",
        "Summary",
        "Notes",
        "Voided at (UTC)",
        "Void reason",
        "Created at (UTC)",
    ];

    public static readonly IReadOnlyList<string> LineHeaders =
    [
        "Invoice ID",
        "Invoice number",
        "Description",
        "Quantity",
        "Unit amount",
        "Tax rate (%)",
        "Tax",
        "Line total",
    ];

    public static readonly IReadOnlyList<string> PaymentHeaders =
    [
        "Invoice ID",
        "Invoice number",
        "Source",
        "Method",
        "Amount",
        "Paid at (UTC)",
        "Reversed at (UTC)",
        "Reversal reason",
    ];

    public static async Task<Result<OfficeDataExport>> Handle(
        ExportOfficeInvoicesQuery query,
        IInvoiceOfficeExportReader reader,
        ILogger<ExportOfficeInvoicesQuery> logger,
        CancellationToken ct
    )
    {
        var total = await reader.CountAsync(query.TenantId, ct);
        if (total > MaxInvoices)
        {
            Audit(logger, query, "denied.too_large", total);
            return Result.Failure<OfficeDataExport>(OfficeInvoicesExportErrors.TooLarge);
        }

        var invoices = new List<IReadOnlyList<string?>>(total);
        var lines = new List<IReadOnlyList<string?>>();
        var payments = new List<IReadOnlyList<string?>>();
        for (var pageIndex = 0; ; pageIndex++)
        {
            var page = await reader.ReadPageAsync(query.TenantId, pageIndex, PageSize, ct);
            foreach (var invoice in page)
            {
                invoices.Add(InvoiceRow(invoice));
                lines.AddRange(invoice.Lines.Select(line => LineRow(invoice, line)));
                payments.AddRange(
                    invoice
                        .Payments.OrderBy(payment => payment.PaidAtUtc)
                        .Select(payment => PaymentRow(invoice, payment))
                );
            }
            // Si crece entre el conteo y la lectura, el tope se respeta igual.
            if (invoices.Count > MaxInvoices)
            {
                Audit(logger, query, "denied.too_large", invoices.Count);
                return Result.Failure<OfficeDataExport>(OfficeInvoicesExportErrors.TooLarge);
            }
            if (page.Count < PageSize)
                break;
        }

        Audit(logger, query, "granted", invoices.Count);
        return Result.Success(
            new OfficeDataExport(
                "invoices",
                [
                    new OfficeExportTable("invoices.csv", InvoiceHeaders, invoices),
                    new OfficeExportTable("invoice-lines.csv", LineHeaders, lines),
                    new OfficeExportTable("invoice-payments.csv", PaymentHeaders, payments),
                ]
            )
        );
    }

    private static IReadOnlyList<string?> InvoiceRow(Invoice invoice) =>
        [
            invoice.Id.ToString(),
            invoice.InvoiceNumber,
            invoice.Status.ToString(),
            Id(invoice.CustomerId),
            Text(invoice.Customer?.Name),
            Text(invoice.Customer?.Email),
            Text(invoice.Customer?.Phone),
            Day(invoice.IssueDate) ?? Day(DateOnly.FromDateTime(invoice.IssueDateUtc)),
            Day(invoice.DueDate) ?? Day(DateOnly.FromDateTime(invoice.DueDateUtc)),
            invoice.Currency,
            Cents(invoice.Subtotal.AmountCents),
            Cents(invoice.DiscountTotal.AmountCents),
            Cents(invoice.TaxTotal.AmountCents),
            Cents(invoice.Total.AmountCents),
            Cents(invoice.AmountPaid.AmountCents),
            Cents(invoice.AmountDue.AmountCents),
            Utc(invoice.PaidAtUtc),
            invoice.PaymentMethod?.ToString(),
            invoice.ReceiptNumber,
            Text(invoice.PoNumber),
            Text(invoice.Summary),
            Text(invoice.Notes),
            Utc(invoice.VoidedAtUtc),
            Text(invoice.VoidReason),
            Utc(invoice.CreatedAtUtc),
        ];

    private static IReadOnlyList<string?> LineRow(Invoice invoice, InvoiceLineItem line) =>
        [
            invoice.Id.ToString(),
            invoice.InvoiceNumber,
            Text(line.Description),
            Number(line.Quantity),
            Cents(line.UnitAmount.AmountCents),
            (line.TaxBasisPoints / 100m).ToString("0.##", CultureInfo.InvariantCulture),
            Cents(line.TaxAmount.AmountCents),
            Cents(line.LineTotal.AmountCents),
        ];

    private static IReadOnlyList<string?> PaymentRow(Invoice invoice, InvoicePayment payment) =>
        [
            invoice.Id.ToString(),
            invoice.InvoiceNumber,
            payment.Source.ToString(),
            payment.Method.ToString(),
            Cents(payment.Amount.AmountCents),
            Utc(payment.PaidAtUtc),
            Utc(payment.ReversedAtUtc),
            Text(payment.ReversalReason),
        ];

    // Auditoría de la descarga: quién, de qué oficina, resultado y cuántas facturas; nunca el contenido.
    private static void Audit(ILogger logger, ExportOfficeInvoicesQuery query, string outcome, int rows) =>
        logger.LogInformation(
            "Office export {Export} by user {UserId} of tenant {TenantId}: {Outcome}, {Rows} rows (correlation {CorrelationId}).",
            "billing.invoices",
            query.RequestedByUserId,
            query.TenantId,
            outcome,
            rows,
            query.CorrelationId
        );
}
