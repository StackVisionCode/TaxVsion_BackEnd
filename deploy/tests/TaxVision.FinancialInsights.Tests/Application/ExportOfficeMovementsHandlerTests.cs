using System.Reflection;
using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Persistence;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.RateLimiting;
using Microsoft.Extensions.Logging;
using TaxVision.FinancialInsights.Api.Controllers;
using TaxVision.FinancialInsights.Application.Imports.Abstractions;
using TaxVision.FinancialInsights.Application.Imports.Exports;
using TaxVision.FinancialInsights.Domain.Imports;
using Xunit;

namespace TaxVision.FinancialInsights.Tests.Application;

/// <summary>CP-08 (D-45): exportación de los movimientos de la oficina con rastro de la descarga.</summary>
public sealed class ExportOfficeMovementsHandlerTests
{
    private static readonly Guid TenantId = Guid.NewGuid();
    private static readonly Guid AdminId = Guid.NewGuid();

    [Fact]
    public async Task Exports_movements_with_only_the_last_four_and_records_the_download()
    {
        var full = Row("=Payroll", "123456789");
        var last4 = Row("Rent", "6789");
        var exports = new FakeExports();
        var logger = new CapturingLogger();

        var result = await ExportOfficeMovementsHandler.Handle(
            new ExportOfficeMovementsQuery(TenantId, AdminId, "corr-1"),
            new FakeReader([full, last4]),
            exports,
            exports,
            logger,
            CancellationToken.None
        );

        Assert.True(result.IsSuccess);
        var table = Assert.Single(result.Value.Tables);
        Assert.Equal("financial-transactions.csv", table.EntryName);
        Assert.Contains("'=Payroll", table.Rows[0]);
        Assert.DoesNotContain(table.Rows.SelectMany(cells => cells), cell => cell == "123456789");
        Assert.Contains("6789", table.Rows[1]);
        var record = Assert.Single(exports.Records);
        Assert.Equal(
            (TenantId, Guid.Empty, AdminId, 2),
            (record.TenantId, record.CustomerId, record.ExportedBy, record.RowCount)
        );
        Assert.Equal(1, exports.Saves);
        Assert.Contains("granted, 2 rows", Assert.Single(logger.Messages));
    }

    [Fact]
    public async Task Refuses_an_office_above_the_cap_without_recording_it()
    {
        var exports = new FakeExports();
        var logger = new CapturingLogger();

        var result = await ExportOfficeMovementsHandler.Handle(
            new ExportOfficeMovementsQuery(TenantId, AdminId, "corr-1"),
            new FakeReader([], ExportOfficeMovementsHandler.MaxRows + 1),
            exports,
            exports,
            logger,
            CancellationToken.None
        );

        Assert.Equal("Export.TooLarge", result.Error.Code);
        Assert.Empty(exports.Records);
        Assert.Contains("denied.too_large", Assert.Single(logger.Messages));
    }

    [Fact]
    public void Only_the_tenant_admin_exports_and_the_route_is_for_closed_offices()
    {
        var action = typeof(FinancialExportsController).GetMethod(nameof(FinancialExportsController.Movements))!;

        Assert.NotNull(action.GetCustomAttribute<ClosedTenantExportRouteAttribute>());
        Assert.Equal("financial.i.office_export", action.GetCustomAttribute<RateLimitAttribute>()?.PolicyName);
        Assert.NotNull(typeof(FinancialExportsController).GetCustomAttribute<DenyPlatformAdminAttribute>());
        Assert.Equal(
            [ActorType.TenantAdmin],
            typeof(FinancialExportsController).GetCustomAttribute<AllowActorTypesAttribute>()!.ActorTypes
        );
    }

    private static OfficeMovementExportRow Row(string description, string account) =>
        new(
            Guid.NewGuid(),
            Guid.NewGuid(),
            "Ana Pérez",
            new DateOnly(2026, 3, 1),
            description,
            FinancialMovement.Credit,
            1_250.5m,
            "USD",
            "Income",
            MovementReviewStatus.Reviewed,
            1,
            "Bank",
            account,
            DateTime.UtcNow,
            null
        );

    private sealed class FakeReader(IReadOnlyList<OfficeMovementExportRow> rows, int? count = null)
        : IOfficeMovementsExportReader
    {
        public Task<int> CountAsync(Guid tenantId, CancellationToken ct = default) =>
            Task.FromResult(count ?? rows.Count);

        public Task<IReadOnlyList<OfficeMovementExportRow>> ReadPageAsync(
            Guid tenantId,
            int pageIndex,
            int pageSize,
            CancellationToken ct = default
        ) =>
            Task.FromResult<IReadOnlyList<OfficeMovementExportRow>>([
                .. rows.Skip(pageIndex * pageSize).Take(pageSize),
            ]);
    }

    private sealed class FakeExports : IMovementExportRecordRepository, IUnitOfWork
    {
        public List<MovementExportRecord> Records { get; } = [];
        public int Saves { get; private set; }

        public Task AddAsync(MovementExportRecord record, CancellationToken ct = default)
        {
            Records.Add(record);
            return Task.CompletedTask;
        }

        public Task<int> SaveChangesAsync(CancellationToken ct = default)
        {
            Saves++;
            return Task.FromResult(1);
        }
    }

    private sealed class CapturingLogger : ILogger<ExportOfficeMovementsQuery>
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
