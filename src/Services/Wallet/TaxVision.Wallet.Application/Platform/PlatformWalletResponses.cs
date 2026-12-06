using TaxVision.Wallet.Application.Activity;
using TaxVision.Wallet.Application.Activity.Abstractions;
using TaxVision.Wallet.Domain.Platform;
using TaxVision.Wallet.Domain.Wallet;

namespace TaxVision.Wallet.Application.Platform;

// DTO de plataforma: nunca datos del medio de pago (etiqueta de tarjeta, referencias del proveedor ni claves).

/// <summary>Saldo de una oficina visto por el operador. Sin monedero: ceros y <c>Exists = false</c>.</summary>
public sealed record PlatformWalletView(
    Guid TenantId,
    bool Exists,
    long PostedMicros,
    long HeldMicros,
    long AvailableMicros,
    string Currency,
    string Status,
    DateTime? UpdatedAtUtc
)
{
    public static PlatformWalletView From(Guid tenantId, Domain.Wallet.Wallet? w) =>
        w is null
            ? new(tenantId, false, 0, 0, 0, Domain.Wallet.Wallet.DefaultCurrency, WalletStatus.Active.ToString(), null)
            : new(
                tenantId,
                true,
                w.PostedMicros,
                w.HeldMicros,
                w.AvailableMicros,
                w.Currency,
                w.Status.ToString(),
                w.UpdatedAtUtc
            );
}

/// <summary>Asiento del ledger para la consola: sin clave de operación ni etiqueta del medio de pago.</summary>
public sealed record PlatformLedgerEntryView(
    Guid Id,
    string Movement,
    long DeltaPostedMicros,
    long DeltaHeldMicros,
    long PostedAfterMicros,
    long HeldAfterMicros,
    string? ReferenceType,
    Guid? ReferenceId,
    string? Description,
    int? Units,
    bool Automatic,
    DateTime CreatedAtUtc
)
{
    public static PlatformLedgerEntryView From(LedgerEntryRow row) =>
        new(
            row.Entry.Id,
            row.Entry.Movement.ToString(),
            row.Entry.DeltaPostedMicros,
            row.Entry.DeltaHeldMicros,
            row.Entry.PostedAfterMicros,
            row.Entry.HeldAfterMicros,
            row.Entry.ReferenceType,
            row.Entry.ReferenceId,
            row.TopUp is { } topUp
                ? (topUp.Automatic ? "Automatic top-up" : "Top-up")
                : TransactionDescriptions.For(row),
            TransactionDescriptions.UnitsFor(row.Entry, row.Reservation),
            row.TopUp?.Automatic ?? false,
            row.Entry.CreatedAtUtc
        );
}

/// <summary>Resultado del ajuste. <paramref name="WasReplay"/> = la clave ya se había aplicado.</summary>
public sealed record PlatformWalletAdjustmentView(
    Guid LedgerEntryId,
    long AmountMicros,
    long PostedMicrosAfter,
    long AvailableMicrosAfter,
    string Currency,
    bool WasReplay
)
{
    public static PlatformWalletAdjustmentView From(LedgerEntry entry, bool wasReplay) =>
        new(
            entry.Id,
            entry.DeltaPostedMicros,
            entry.PostedAfterMicros,
            entry.PostedAfterMicros - entry.HeldAfterMicros,
            Domain.Wallet.Wallet.DefaultCurrency,
            wasReplay
        );
}

/// <summary>
/// Gasto global del rango: consumido neto (Consume − UsageRefund), recargas, premios netos y ajustes del operador;
/// más la foto actual de los monederos y las oficinas que más gastaron.
/// </summary>
public sealed record PlatformWalletSpendView(
    DateTime FromUtc,
    DateTime ToUtcExclusive,
    string Currency,
    long SpentMicros,
    long TopUpMicros,
    long RewardMicros,
    long AdjustmentCreditMicros,
    long AdjustmentDebitMicros,
    int WalletCount,
    int FrozenWalletCount,
    long PostedMicros,
    long HeldMicros,
    IReadOnlyList<PlatformTenantSpendView> TopTenants
);

public sealed record PlatformTenantSpendView(Guid TenantId, long SpentMicros);

public sealed record WalletPlatformSettingsView(long MaxAdjustmentMicros, DateTime UpdatedAtUtc, Guid? UpdatedByUserId)
{
    public static WalletPlatformSettingsView From(WalletPlatformSettings s) =>
        new(s.MaxAdjustmentMicros, s.UpdatedAtUtc, s.UpdatedByUserId == Guid.Empty ? null : s.UpdatedByUserId);
}
