using System.Reflection;
using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.RateLimiting;
using Microsoft.Extensions.Logging;
using TaxVision.Billing.Api.Controllers;
using TaxVision.Billing.Application.Invoices.ExportOfficeInvoices;
using TaxVision.Billing.Domain.Invoices;
using TaxVision.Billing.Domain.ValueObjects;
using Xunit;

namespace TaxVision.Billing.Tests.Application;

/// <summary>CP-08 (D-45): exportación de las facturas de la oficina, sin el identificador fiscal del cliente.</summary>
public sealed class ExportOfficeInvoicesHandlerTests
{
    private static readonly Guid TenantId = Guid.NewGuid();
    private static readonly Guid AdminId = Guid.NewGuid();
    private static readonly DateTime Now = new(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task Exports_invoices_lines_and_payments_without_the_tax_id()
    {
        var invoice = Invoice
            .CreateDraft(
                TenantId,
                AdminId,
                new CustomerSnapshot(Guid.NewGuid(), "Ana Pérez", "ana@example.com", null, "123-45-6789", null),
                "USD",
                [new DraftInvoiceLine("=Tax preparation", 2, 7_550, 0)],
                null,
                Now
            )
            .Value;
        Assert.True(
            invoice.Issue(InvoiceNumber.Create("INV-2026-00001").Value, Now, Now.AddDays(30), AdminId).IsSuccess
        );
        var logger = new CapturingLogger();

        var result = await ExportOfficeInvoicesHandler.Handle(
            new ExportOfficeInvoicesQuery(TenantId, AdminId, "corr-1"),
            new FakeReader([invoice]),
            logger,
            CancellationToken.None
        );

        Assert.True(result.IsSuccess);
        var export = result.Value;
        Assert.Equal("invoices", export.BaseName);
        Assert.Equal(
            ["invoices.csv", "invoice-lines.csv", "invoice-payments.csv"],
            export.Tables.Select(table => table.EntryName)
        );
        var row = Assert.Single(export.Tables[0].Rows);
        Assert.Contains("INV-2026-00001", row);
        Assert.Contains("Ana Pérez", row);
        Assert.Contains("151.00", row);
        var line = Assert.Single(export.Tables[1].Rows);
        Assert.Contains("'=Tax preparation", line);
        Assert.DoesNotContain(
            export.Tables.SelectMany(table => table.Rows).SelectMany(cells => cells),
            cell => cell?.Contains("6789") == true
        );
        Assert.Contains("granted, 1 rows", Assert.Single(logger.Messages));
    }

    [Fact]
    public async Task Refuses_an_office_above_the_cap_and_audits_it()
    {
        var logger = new CapturingLogger();

        var result = await ExportOfficeInvoicesHandler.Handle(
            new ExportOfficeInvoicesQuery(TenantId, AdminId, "corr-1"),
            new FakeReader([], ExportOfficeInvoicesHandler.MaxInvoices + 1),
            logger,
            CancellationToken.None
        );

        Assert.True(result.IsFailure);
        Assert.Equal("Export.TooLarge", result.Error.Code);
        Assert.Contains("denied.too_large", Assert.Single(logger.Messages));
    }

    [Fact]
    public void Only_the_tenant_admin_exports_and_the_route_is_for_closed_offices()
    {
        var action = typeof(BillingExportsController).GetMethod(nameof(BillingExportsController.Invoices))!;

        Assert.NotNull(action.GetCustomAttribute<ClosedTenantExportRouteAttribute>());
        Assert.Equal("billing.i.office_export", action.GetCustomAttribute<RateLimitAttribute>()?.PolicyName);
        Assert.NotNull(typeof(BillingExportsController).GetCustomAttribute<DenyPlatformAdminAttribute>());
        Assert.Equal(
            [ActorType.TenantAdmin],
            typeof(BillingExportsController).GetCustomAttribute<AllowActorTypesAttribute>()!.ActorTypes
        );
    }

    private sealed class FakeReader(IReadOnlyList<Invoice> invoices, int? count = null) : IInvoiceOfficeExportReader
    {
        public Task<int> CountAsync(Guid tenantId, CancellationToken ct = default) =>
            Task.FromResult(count ?? invoices.Count);

        public Task<IReadOnlyList<Invoice>> ReadPageAsync(
            Guid tenantId,
            int pageIndex,
            int pageSize,
            CancellationToken ct = default
        ) => Task.FromResult<IReadOnlyList<Invoice>>([.. invoices.Skip(pageIndex * pageSize).Take(pageSize)]);
    }

    private sealed class CapturingLogger : ILogger<ExportOfficeInvoicesQuery>
    {
        public List<string> Messages { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter
        ) => Messages.Add(formatter(state, exception));
    }
}
