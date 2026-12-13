using System.Reflection;
using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.RateLimiting;
using Microsoft.Extensions.Logging;
using TaxVision.Sms.Api.Controllers;
using TaxVision.Sms.Application.Messages.Exports;
using Xunit;

namespace TaxVision.Sms.Tests.Application;

/// <summary>CP-08 (D-45): exportación de los SMS de la oficina y su lista de bajas.</summary>
public sealed class ExportOfficeSmsHandlerTests
{
    private static readonly Guid TenantId = Guid.NewGuid();
    private static readonly Guid AdminId = Guid.NewGuid();

    [Fact]
    public async Task Exports_messages_and_opt_outs()
    {
        var message = new SmsExportMessageRow(
            Guid.NewGuid(),
            new DateTime(2026, 12, 1, 15, 0, 0, DateTimeKind.Utc),
            Guid.NewGuid(),
            "Ana Pérez",
            "+15551234567",
            "=Your return is ready",
            "Delivered",
            1,
            "crm",
            AdminId,
            null,
            null,
            null,
            ["w2.pdf"]
        );
        var optOut = new SmsExportOptOutRow(Guid.NewGuid(), "+15557654321", "OptedOut", "STOP", DateTime.UtcNow, null);
        var logger = new CapturingLogger();

        var result = await ExportOfficeSmsHandler.Handle(
            new ExportOfficeSmsQuery(TenantId, AdminId, "corr-1"),
            new FakeReader([message], [optOut]),
            logger,
            CancellationToken.None
        );

        Assert.True(result.IsSuccess);
        Assert.Equal(
            ["text-messages.csv", "text-message-opt-outs.csv"],
            result.Value.Tables.Select(table => table.EntryName)
        );
        var row = Assert.Single(result.Value.Tables[0].Rows);
        Assert.Contains("'=Your return is ready", row);
        Assert.Contains("2026-12-01T15:00:00Z", row);
        Assert.Contains("w2.pdf", row);
        Assert.Contains("STOP", Assert.Single(result.Value.Tables[1].Rows));
        Assert.Contains("granted, 1 rows", Assert.Single(logger.Messages));
    }

    [Fact]
    public async Task Refuses_an_office_above_the_cap_and_audits_it()
    {
        var logger = new CapturingLogger();

        var result = await ExportOfficeSmsHandler.Handle(
            new ExportOfficeSmsQuery(TenantId, AdminId, "corr-1"),
            new FakeReader([], [], ExportOfficeSmsHandler.MaxMessages + 1),
            logger,
            CancellationToken.None
        );

        Assert.Equal("Export.TooLarge", result.Error.Code);
        Assert.Contains("denied.too_large", Assert.Single(logger.Messages));
    }

    [Fact]
    public void Only_the_tenant_admin_exports_and_the_route_is_for_closed_offices()
    {
        var action = typeof(SmsExportsController).GetMethod(nameof(SmsExportsController.Messages))!;

        Assert.NotNull(action.GetCustomAttribute<ClosedTenantExportRouteAttribute>());
        Assert.Equal("sms.i.office_export", action.GetCustomAttribute<RateLimitAttribute>()?.PolicyName);
        Assert.NotNull(typeof(SmsExportsController).GetCustomAttribute<DenyPlatformAdminAttribute>());
        Assert.Equal(
            [ActorType.TenantAdmin],
            typeof(SmsExportsController).GetCustomAttribute<AllowActorTypesAttribute>()!.ActorTypes
        );
    }

    private sealed class FakeReader(
        IReadOnlyList<SmsExportMessageRow> messages,
        IReadOnlyList<SmsExportOptOutRow> optOuts,
        int? count = null
    ) : ISmsOfficeExportReader
    {
        public Task<int> CountMessagesAsync(Guid tenantId, CancellationToken ct = default) =>
            Task.FromResult(count ?? messages.Count);

        public Task<IReadOnlyList<SmsExportMessageRow>> ReadMessagesAsync(
            Guid tenantId,
            int pageIndex,
            int pageSize,
            CancellationToken ct = default
        ) =>
            Task.FromResult<IReadOnlyList<SmsExportMessageRow>>([
                .. messages.Skip(pageIndex * pageSize).Take(pageSize),
            ]);

        public Task<IReadOnlyList<SmsExportOptOutRow>> ReadOptOutsAsync(
            Guid tenantId,
            CancellationToken ct = default
        ) => Task.FromResult(optOuts);
    }

    private sealed class CapturingLogger : ILogger<ExportOfficeSmsQuery>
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
