using TaxVision.Wallet.Application.Activity;
using TaxVision.Wallet.Application.Activity.Abstractions;
using TaxVision.Wallet.Domain.Settings;
using TaxVision.Wallet.Domain.Wallet;

namespace TaxVision.Wallet.Application.Wallet;

/// <summary>
/// Vista del saldo — respuesta de <c>GET /wallet</c> (00_Plan §8). Montos en <b>micros</b> (string en JSON
/// para preservar <c>long</c> en clientes JS — lo serializa el controller/options).
/// </summary>
public sealed record WalletView(
    long PostedMicros,
    long HeldMicros,
    long AvailableMicros,
    string Currency,
    string Status,
    DateTime UpdatedAtUtc,
    // Señales del navbar, al final para no mover el contrato: umbral 0 = sin aviso.
    long LowBalanceThresholdMicros,
    bool IsLowBalance,
    string AutoRechargeStatus,
    string? AutoRechargePausedReason,
    // Congelado porque se reembolsó o disputó una recarga ya gastada: se descongela solo al cubrir la deuda.
    bool FrozenForNegativeBalance = false
)
{
    public static WalletView From(Domain.Wallet.Wallet w, WalletSettings s) =>
        new(
            w.PostedMicros,
            w.HeldMicros,
            w.AvailableMicros,
            w.Currency,
            w.Status.ToString(),
            w.UpdatedAtUtc,
            s.LowBalanceThresholdMicros,
            s.LowBalanceThresholdMicros > 0 && w.AvailableMicros < s.LowBalanceThresholdMicros,
            s.AutoRechargeStatus.ToString(),
            s.AutoRechargePausedReason?.ToString(),
            w.FrozenForNegativeBalance
        );

    /// <summary>Saldo cero para un tenant sin monedero aún (zero-balance view), con los ajustes de fábrica.</summary>
    public static WalletView Zero() =>
        new(
            0,
            0,
            0,
            Domain.Wallet.Wallet.DefaultCurrency,
            WalletStatus.Active.ToString(),
            DateTime.UtcNow,
            WalletSettings.DefaultLowBalanceThresholdMicros,
            true,
            Domain.Settings.AutoRechargeStatus.Off.ToString(),
            null
        );
}

/// <summary>
/// Respuesta de <c>POST /wallet/top-ups</c>: la orden recién creada + la URL del checkout hosteado del
/// proveedor a la que el front redirige. El saldo se acredita al confirmarse el pago (no acá).
/// </summary>
public sealed record TopUpCheckoutView(TopUpView TopUp, string CheckoutUrl, DateTime ExpiresAtUtc);

/// <summary>Vista de una orden de recarga — respuesta de <c>POST /wallet/top-ups</c> y <c>GET /wallet/top-ups/{id}</c>.</summary>
public sealed record TopUpView(
    Guid Id,
    long AmountCents,
    string Currency,
    string Status,
    DateTime CreatedAtUtc,
    DateTime UpdatedAtUtc
)
{
    public static TopUpView From(WalletTopUp t) =>
        new(t.Id, t.AmountCents, t.Currency, t.Status.ToString(), t.CreatedAtUtc, t.UpdatedAtUtc);
}

/// <summary>Vista de un asiento del ledger (dos deltas) — item de <c>GET /wallet/transactions</c>.</summary>
public sealed record LedgerEntryView(
    Guid Id,
    string Movement,
    long DeltaPostedMicros,
    long DeltaHeldMicros,
    long PostedAfterMicros,
    long HeldAfterMicros,
    string OperationKey,
    Guid? ReferenceId,
    DateTime CreatedAtUtc,
    string? ReferenceType = null,
    string? Description = null,
    int? Units = null,
    Guid? RequestedByUserId = null,
    bool Automatic = false
)
{
    public static LedgerEntryView From(LedgerEntry e) =>
        new(
            e.Id,
            e.Movement.ToString(),
            e.DeltaPostedMicros,
            e.DeltaHeldMicros,
            e.PostedAfterMicros,
            e.HeldAfterMicros,
            e.OperationKey,
            e.ReferenceId,
            e.CreatedAtUtc,
            e.ReferenceType
        );

    /// <summary>Con la foto de su reserva o su recarga: la fila dice qué fue sin otra llamada.</summary>
    public static LedgerEntryView From(LedgerEntryRow row) =>
        From(row.Entry) with
        {
            Description = TransactionDescriptions.For(row),
            Units = TransactionDescriptions.UnitsFor(row.Entry, row.Reservation),
            RequestedByUserId = row.Reservation?.RequestedByUserId ?? row.TopUp?.RequestedByUserId,
            Automatic = row.TopUp?.Automatic ?? false,
        };
}
