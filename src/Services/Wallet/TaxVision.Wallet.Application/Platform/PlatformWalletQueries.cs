using BuildingBlocks.Common;
using BuildingBlocks.Results;
using BuildingBlocks.TimeZones;
using TaxVision.Wallet.Application.Activity;
using TaxVision.Wallet.Application.Activity.Abstractions;
using TaxVision.Wallet.Application.Settings.Abstractions;
using TaxVision.Wallet.Application.Wallet.Abstractions;
using TaxVision.Wallet.Domain.Platform;

namespace TaxVision.Wallet.Application.Platform;

/// <summary>Saldo de una oficina para la consola. Leer no crea el monedero.</summary>
public sealed record GetPlatformWalletQuery(Guid TenantId);

public static class GetPlatformWalletHandler
{
    public static async Task<Result<PlatformWalletView>> Handle(
        GetPlatformWalletQuery query,
        IWalletRepository wallets,
        CancellationToken ct
    )
    {
        var wallet = await wallets.GetByTenantAsync(query.TenantId, Domain.Wallet.Wallet.DefaultCurrency, ct);
        return Result.Success(PlatformWalletView.From(query.TenantId, wallet));
    }
}

/// <summary>Ledger de una oficina para la consola; mismos filtros que el de la oficina.</summary>
public sealed record ListPlatformLedgerQuery(
    Guid TenantId,
    int Page,
    int Size,
    TransactionKind Kind = TransactionKind.All,
    string? From = null,
    string? To = null
);

public static class ListPlatformLedgerHandler
{
    public static async Task<Result<PagedResult<PlatformLedgerEntryView>>> Handle(
        ListPlatformLedgerQuery query,
        IWalletActivityReader reader,
        IOfficeTimeZone officeTimeZone,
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
        return Result.Success(new PagedResult<PlatformLedgerEntryView>(items, page.Page, page.Size, page.TotalCount));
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
