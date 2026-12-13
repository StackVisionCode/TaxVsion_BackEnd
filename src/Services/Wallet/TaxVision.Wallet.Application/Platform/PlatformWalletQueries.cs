using BuildingBlocks.Common;
using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Platform.OperatorAudit;
using BuildingBlocks.Results;
using BuildingBlocks.TimeZones;
using TaxVision.Wallet.Application.Activity;
using TaxVision.Wallet.Application.Activity.Abstractions;
using TaxVision.Wallet.Application.Activity.Queries;
using TaxVision.Wallet.Application.Settings.Abstractions;
using TaxVision.Wallet.Application.Wallet.Abstractions;
using TaxVision.Wallet.Domain.Platform;
using Wolverine;

namespace TaxVision.Wallet.Application.Platform;

/// <summary>Saldo de una oficina para la consola. Leer no crea el monedero.</summary>
public sealed record GetPlatformWalletQuery(Guid TenantId, PlatformOperatorStamp? Operator = null);

public static class GetPlatformWalletHandler
{
    public static async Task<Result<PlatformWalletView>> Handle(
        GetPlatformWalletQuery query,
        IWalletRepository wallets,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var wallet = await wallets.GetByTenantAsync(query.TenantId, Domain.Wallet.Wallet.DefaultCurrency, ct);
        var recorded = await PlatformWalletReadAudit.RecordAsync(
            query.Operator,
            WalletOperatorAudit.WalletViewed,
            query.TenantId,
            new { exists = wallet is not null },
            unitOfWork,
            bus
        );
        return recorded.IsFailure
            ? Result.Failure<PlatformWalletView>(recorded.Error)
            : Result.Success(PlatformWalletView.From(query.TenantId, wallet));
    }
}

/// <summary>Ledger de una oficina para la consola; mismos filtros que el de la oficina.</summary>
public sealed record ListPlatformLedgerQuery(
    Guid TenantId,
    int Page,
    int Size,
    TransactionKind Kind = TransactionKind.All,
    string? From = null,
    string? To = null,
    PlatformOperatorStamp? Operator = null
);

public static class ListPlatformLedgerHandler
{
    public static async Task<Result<PagedResult<PlatformLedgerEntryView>>> Handle(
        ListPlatformLedgerQuery query,
        IWalletActivityReader reader,
        IOfficeTimeZone officeTimeZone,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var zone = await officeTimeZone.ResolveAsync(query.TenantId, ct);
        var range = OfficeDates.ToUtcRange(query.From, query.To, zone);
        if (range.IsFailure)
            return Result.Failure<PagedResult<PlatformLedgerEntryView>>(range.Error);

        var filter = new TransactionFilter(query.Kind, range.Value.FromUtc, range.Value.ToUtcExclusive);
        var page = await reader.ListAsync(query.TenantId, filter, query.Page, query.Size, ct);
        var items = page.Items.Select(PlatformLedgerEntryView.From).ToList();
        var recorded = await PlatformWalletReadAudit.RecordAsync(
            query.Operator,
            WalletOperatorAudit.LedgerViewed,
            query.TenantId,
            new
            {
                kind = query.Kind.ToString(),
                from = query.From,
                to = query.To,
                page = page.Page,
                size = page.Size,
                rows = items.Count,
                total = page.TotalCount,
            },
            unitOfWork,
            bus
        );
        if (recorded.IsFailure)
            return Result.Failure<PagedResult<PlatformLedgerEntryView>>(recorded.Error);
        return Result.Success(new PagedResult<PlatformLedgerEntryView>(items, page.Page, page.Size, page.TotalCount));
    }
}

/// <summary>F3-02 (PC-15): registra la lectura del operador con filtros y conteos, nunca las filas.</summary>
/// <summary>El gasto de una oficina visto desde la consola: misma cuenta que ve la oficina, más el registro.</summary>
public sealed record GetPlatformWalletSummaryQuery(
    Guid TenantId,
    string? From,
    string? To,
    PlatformOperatorStamp? Operator = null
);

public static class GetPlatformWalletSummaryHandler
{
    public static async Task<Result<WalletSummaryView>> Handle(
        GetPlatformWalletSummaryQuery query,
        IWalletActivityReader reader,
        IWalletRepository wallets,
        IOfficeTimeZone officeTimeZone,
        TimeProvider clock,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var summary = await GetWalletSummaryHandler.Handle(
            new GetWalletSummaryQuery(query.TenantId, query.From, query.To),
            reader,
            wallets,
            officeTimeZone,
            clock,
            ct
        );
        if (summary.IsFailure)
            return summary;

        // F3-02 (PC-15): se registra el rango pedido, nunca las cifras.
        var audited = await PlatformWalletReadAudit.RecordAsync(
            query.Operator,
            WalletOperatorAudit.SummaryViewed,
            query.TenantId,
            new { query.From, query.To },
            unitOfWork,
            bus
        );
        return audited.IsFailure ? Result.Failure<WalletSummaryView>(audited.Error) : summary;
    }
}

internal static class PlatformWalletReadAudit
{
    public static async Task<Result> RecordAsync(
        PlatformOperatorStamp? stamp,
        string action,
        Guid tenantId,
        object details,
        IUnitOfWork unitOfWork,
        IMessageBus bus
    )
    {
        var audit = WalletOperatorAudit.Build(
            stamp,
            action,
            WalletOperatorAudit.WalletResource,
            tenantId.ToString(),
            targetTenantId: tenantId,
            after: details,
            sensitiveRead: true
        );
        if (audit.IsFailure)
            return Result.Failure(audit.Error);
        if (audit.Value is null)
            return Result.Success();

        await unitOfWork.SaveChangesAsync();
        await WalletOperatorAudit.PublishAsync(bus, audit.Value);
        return Result.Success();
    }
}

/// <summary>Gasto global en UTC. Sin rango: los últimos 30 días. Máximo 366 días.</summary>
public sealed record GetPlatformWalletSpendQuery(string? From, string? To, int Top = 10);

public static class GetPlatformWalletSpendHandler
{
    public const int DefaultDays = 30;
    public const int MaxDays = 366;
    public const int MaxTop = 50;

    public static async Task<Result<PlatformWalletSpendView>> Handle(
        GetPlatformWalletSpendQuery query,
        IPlatformWalletReader reader,
        TimeProvider clock,
        CancellationToken ct
    )
    {
        var range = OfficeDates.ToUtcRange(query.From, query.To, ResolvedTimeZone.Utc);
        if (range.IsFailure)
            return Result.Failure<PlatformWalletSpendView>(range.Error);

        var to = range.Value.ToUtcExclusive ?? clock.GetUtcNow().UtcDateTime;
        var from = range.Value.FromUtc ?? to.AddDays(-DefaultDays);
        if (from >= to || (to - from).TotalDays > MaxDays)
            return Result.Failure<PlatformWalletSpendView>(WalletActivityErrors.InvalidDateRange);

        var top = Math.Clamp(query.Top, 1, MaxTop);
        return Result.Success(await reader.GetSpendAsync(from, to, top, ct));
    }
}

/// <summary>Ajustes de plataforma de Wallet (tope por ajuste).</summary>
public sealed record GetWalletPlatformSettingsQuery;

public static class GetWalletPlatformSettingsHandler
{
    public static async Task<Result<WalletPlatformSettingsView>> Handle(
        GetWalletPlatformSettingsQuery query,
        IWalletPlatformSettingsRepository repository,
        CancellationToken ct
    ) =>
        Result.Success(
            WalletPlatformSettingsView.From(await repository.GetAsync(ct) ?? WalletPlatformSettings.Defaults())
        );
}
