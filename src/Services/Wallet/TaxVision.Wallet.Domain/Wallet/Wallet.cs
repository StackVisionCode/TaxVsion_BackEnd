using BuildingBlocks.Domain;
using BuildingBlocks.Results;
using TaxVision.Wallet.Domain.ValueObjects;
using TaxVision.Wallet.Domain.Wallet.Events;

namespace TaxVision.Wallet.Domain.Wallet;

/// <summary>
/// Aggregate root del monedero (00_Plan §3, modelo v3) — uno por <c>(TenantId, Currency)</c>, saldo en
/// <b>micros</b> (millonésimas de USD, <c>long</c>). Lleva DOS cantidades: <see cref="PostedMicros"/>
/// (dinero confirmado) y <see cref="HeldMicros"/> (reservado). <see cref="AvailableMicros"/> = Posted − Held.
///
/// <para>Invariantes: <c>HeldMicros &gt;= 0</c> y <c>PostedMicros &gt;= HeldMicros</c>, salvo congelado: un reembolso o
/// contracargo de una recarga puede dejar deuda. Cada mutación agrega un
/// <see cref="LedgerEntry"/> con sus dos deltas y devuelve ese asiento para que el repo lo persista
/// (append-only); la idempotencia por <c>opKey</c> la garantiza el índice único
/// <c>(TenantId, OperationKey)</c> del ledger.</para>
/// </summary>
public sealed class Wallet : AggregateRoot
{
    public const string DefaultCurrency = "USD";

    private Wallet() { }

    public string Currency { get; private set; } = DefaultCurrency;

    /// <summary>Dinero confirmado (micros).</summary>
    public long PostedMicros { get; private set; }

    /// <summary>Saldo reservado por holds abiertos (micros).</summary>
    public long HeldMicros { get; private set; }

    /// <summary>Disponible para gastar = Posted − Held.</summary>
    public long AvailableMicros => PostedMicros - HeldMicros;

    /// <summary>
    /// Parte de <see cref="PostedMicros"/> que viene de premios y no se gastó (el gasto usa primero el premio). Es lo
    /// único que puede revertirse de un premio (D-90): nunca dinero recargado.
    /// </summary>
    public long RewardMicros { get; private set; }

    public WalletStatus Status { get; private set; } = WalletStatus.Active;

    /// <summary>Se congeló solo por saldo negativo: se descongela solo al cubrir la deuda.</summary>
    public bool FrozenForNegativeBalance { get; private set; }

    /// <summary>Lo que falta para cubrir la deuda; 0 sin deuda.</summary>
    public long ShortfallMicros => Math.Max(0, -AvailableMicros);

    public DateTime UpdatedAtUtc { get; private set; }

    /// <summary>Token de concurrencia optimista (<c>rowversion</c>).</summary>
    public byte[] RowVersion { get; private set; } = [];

    // ------------------------------------------------------------------ factory
    public static Result<Wallet> Create(Guid tenantId, string currency = DefaultCurrency)
    {
        if (tenantId == Guid.Empty)
            return Result.Failure<Wallet>(WalletErrors.TenantRequired);
        if (string.IsNullOrWhiteSpace(currency))
            return Result.Failure<Wallet>(WalletErrors.CurrencyRequired);

        var wallet = new Wallet
        {
            Id = Guid.NewGuid(),
            Currency = currency.Trim().ToUpperInvariant(),
            PostedMicros = 0,
            HeldMicros = 0,
            Status = WalletStatus.Active,
            UpdatedAtUtc = DateTime.UtcNow,
        };
        wallet.SetTenant(tenantId);
        return Result.Success(wallet);
    }

    // ------------------------------------------------------------------ movimientos (dos deltas)

    /// <summary>TopUp (+a, 0): acredita un pago confirmado. Permitido aun en <see cref="WalletStatus.Frozen"/>.</summary>
    public Result<LedgerEntry> Credit(
        WalletMoney amount,
        string opKey,
        Guid? referenceId = null,
        string? referenceType = null
    ) => Apply(MovementType.TopUp, deltaPosted: amount.Micros, deltaHeld: 0, amount, opKey, referenceId, referenceType);

    /// <summary>
    /// Reward (+a, 0): acredita un premio. Igual que <see cref="Credit"/> pero con movimiento propio para que el
    /// ledger distinga el dinero que entra por un pago (TopUp) del que entra por un premio. Permitido aun en
    /// <see cref="WalletStatus.Frozen"/>: acreditar nunca saca dinero.
    /// </summary>
    public Result<LedgerEntry> CreditReward(
        WalletMoney amount,
        string opKey,
        Guid? referenceId = null,
        string? referenceType = null
    ) =>
        Apply(MovementType.Reward, deltaPosted: amount.Micros, deltaHeld: 0, amount, opKey, referenceId, referenceType);

    /// <summary>
    /// RewardReversal (−a, 0): revierte un premio ya acreditado (reembolso/contracargo dentro de la ventana). Solo
    /// procede si lo cubren el saldo de premios (nunca dinero recargado, D-90) y el saldo DISPONIBLE (no retenido); si
    /// no alcanza, el consumidor lo reintenta o lo manda a revisión.
    /// </summary>
    public Result<LedgerEntry> ReverseReward(
        WalletMoney amount,
        string opKey,
        Guid? referenceId = null,
        string? referenceType = null
    )
    {
        if (amount.Currency == Currency && amount.Micros > RewardMicros)
            return Result.Failure<LedgerEntry>(WalletErrors.InsufficientRewardBalance);
        if (amount.Currency == Currency && amount.Micros > AvailableMicros)
            return Result.Failure<LedgerEntry>(WalletErrors.InsufficientFunds);

        return Apply(
            MovementType.RewardReversal,
            deltaPosted: -amount.Micros,
            deltaHeld: 0,
            amount,
            opKey,
            referenceId,
            referenceType
        );
    }

    /// <summary>Reserve (0, +a): aparta disponible. Requiere <see cref="AvailableMicros"/> ≥ a y wallet no congelada.</summary>
    public Result<LedgerEntry> Reserve(
        WalletMoney amount,
        string opKey,
        Guid? referenceId = null,
        string? referenceType = null
    )
    {
        if (amount.Currency != Currency)
            return Result.Failure<LedgerEntry>(WalletErrors.CurrencyMismatch);
        if (Status == WalletStatus.Frozen)
            return Result.Failure<LedgerEntry>(WalletErrors.Frozen);
        if (AvailableMicros < amount.Micros)
            return Result.Failure<LedgerEntry>(WalletErrors.InsufficientFunds);
        return Apply(
            MovementType.Reserve,
            deltaPosted: 0,
            deltaHeld: amount.Micros,
            amount,
            opKey,
            referenceId,
            referenceType
        );
    }

    /// <summary>Consume (−a, −a): cobra parte de una reserva. Requiere Held ≥ a (y por invariante Posted ≥ a).</summary>
    public Result<LedgerEntry> Consume(
        WalletMoney amount,
        string opKey,
        Guid? referenceId = null,
        string? referenceType = null
    )
    {
        var covered = EnsureHoldCovers(amount);
        if (covered.IsFailure)
            return Result.Failure<LedgerEntry>(covered.Error);
        return Apply(
            MovementType.Consume,
            deltaPosted: -amount.Micros,
            deltaHeld: -amount.Micros,
            amount,
            opKey,
            referenceId,
            referenceType
        );
    }

    /// <summary>Release (0, −a): libera reserva no usada (NO es un refund). Requiere Held ≥ a.</summary>
    public Result<LedgerEntry> Release(
        WalletMoney amount,
        string opKey,
        Guid? referenceId = null,
        string? referenceType = null
    )
    {
        var covered = EnsureHoldCovers(amount);
        if (covered.IsFailure)
            return Result.Failure<LedgerEntry>(covered.Error);
        return Apply(
            MovementType.Release,
            deltaPosted: 0,
            deltaHeld: -amount.Micros,
            amount,
            opKey,
            referenceId,
            referenceType
        );
    }

    /// <summary>Comprueba sin mutar que lo reservado cubre el monto, para validar antes de tocar otro agregado.</summary>
    public Result EnsureHoldCovers(WalletMoney amount)
    {
        if (amount.Currency != Currency)
            return Result.Failure(WalletErrors.CurrencyMismatch);
        return HeldMicros < amount.Micros ? Result.Failure(WalletErrors.InsufficientHold) : Result.Success();
    }

    /// <summary>UsageRefund (+a, 0): devuelve un consumo ya cobrado.</summary>
    public Result<LedgerEntry> Refund(
        WalletMoney amount,
        string opKey,
        Guid? referenceId = null,
        string? referenceType = null
    ) =>
        Apply(
            MovementType.UsageRefund,
            deltaPosted: amount.Micros,
            deltaHeld: 0,
            amount,
            opKey,
            referenceId,
            referenceType
        );

    /// <summary>
    /// FundingReversal (−a, 0): el pago de una recarga se reembolsó o se disputó. No pide saldo: si queda deuda, el
    /// monedero se congela.
    /// </summary>
    public Result<LedgerEntry> ReverseFunding(
        WalletMoney amount,
        string opKey,
        Guid? referenceId = null,
        string? referenceType = null
    )
    {
        var reversed = Apply(
            MovementType.FundingReversal,
            deltaPosted: -amount.Micros,
            deltaHeld: 0,
            amount,
            opKey,
            referenceId,
            referenceType
        );
        if (reversed.IsSuccess && ShortfallMicros > 0 && Status == WalletStatus.Active)
        {
            Status = WalletStatus.Frozen;
            FrozenForNegativeBalance = true;
            AddDomainEvent(
                new WalletFrozenForNegativeBalanceDomainEvent(Id, TenantId, ShortfallMicros, Currency, UpdatedAtUtc)
            );
        }
        return reversed;
    }

    /// <summary>FundingReversal (+a, 0): la disputa del pago se ganó y el dinero vuelve.</summary>
    public Result<LedgerEntry> RestoreFunding(
        WalletMoney amount,
        string opKey,
        Guid? referenceId = null,
        string? referenceType = null
    ) =>
        Apply(
            MovementType.FundingReversal,
            deltaPosted: amount.Micros,
            deltaHeld: 0,
            amount,
            opKey,
            referenceId,
            referenceType
        );

    /// <summary>Adjustment (±a, 0): corrección económica autorizada. <paramref name="delta"/> puede ser negativo.</summary>
    public Result<LedgerEntry> Adjust(
        WalletMoney delta,
        string opKey,
        Guid? referenceId = null,
        string? referenceType = null
    )
    {
        if (delta.Currency != Currency)
            return Result.Failure<LedgerEntry>(WalletErrors.CurrencyMismatch);
        var deltaMicros = delta.Micros;
        if (deltaMicros == 0)
            return Result.Failure<LedgerEntry>(WalletErrors.AmountNotPositive);
        if (string.IsNullOrWhiteSpace(opKey))
            return Result.Failure<LedgerEntry>(WalletErrors.OperationKeyRequired);
        if (deltaMicros < 0 && PostedMicros + deltaMicros < HeldMicros)
            return Result.Failure<LedgerEntry>(WalletErrors.InsufficientFunds);

        PostedMicros += deltaMicros;
        UpdatedAtUtc = DateTime.UtcNow;
        SettleBalanceRules(MovementType.Adjustment, deltaMicros);
        RaiseBalanceChanged(MovementType.Adjustment);
        return Result.Success(
            LedgerEntry.Create(
                TenantId,
                MovementType.Adjustment,
                deltaMicros,
                0,
                PostedMicros,
                HeldMicros,
                opKey,
                referenceId,
                referenceType
            )
        );
    }

    /// <summary>Congela: bloquea reservas nuevas; acreditar sigue permitido.</summary>
    public Result Freeze()
    {
        // Congelar a mano uno que se congeló por deuda lo deja congelado aunque la paguen.
        if (Status == WalletStatus.Frozen && !FrozenForNegativeBalance)
            return Result.Failure(WalletErrors.AlreadyFrozen);
        Status = WalletStatus.Frozen;
        FrozenForNegativeBalance = false;
        UpdatedAtUtc = DateTime.UtcNow;
        return Result.Success();
    }

    public Result Unfreeze()
    {
        if (Status != WalletStatus.Frozen)
            return Result.Failure(WalletErrors.NotFrozen);
        if (ShortfallMicros > 0)
            return Result.Failure(WalletErrors.NegativeBalance);
        Status = WalletStatus.Active;
        FrozenForNegativeBalance = false;
        UpdatedAtUtc = DateTime.UtcNow;
        return Result.Success();
    }

    // ------------------------------------------------------------------ core
    private Result<LedgerEntry> Apply(
        MovementType movement,
        long deltaPosted,
        long deltaHeld,
        WalletMoney amount,
        string opKey,
        Guid? referenceId,
        string? referenceType
    )
    {
        if (amount.Currency != Currency)
            return Result.Failure<LedgerEntry>(WalletErrors.CurrencyMismatch);
        if (amount.Micros <= 0)
            return Result.Failure<LedgerEntry>(WalletErrors.AmountNotPositive);
        if (string.IsNullOrWhiteSpace(opKey))
            return Result.Failure<LedgerEntry>(WalletErrors.OperationKeyRequired);

        PostedMicros += deltaPosted;
        HeldMicros += deltaHeld;
        UpdatedAtUtc = DateTime.UtcNow;
        SettleBalanceRules(movement, deltaPosted);
        RaiseBalanceChanged(movement);

        return Result.Success(
            LedgerEntry.Create(
                TenantId,
                movement,
                deltaPosted,
                deltaHeld,
                PostedMicros,
                HeldMicros,
                opKey,
                referenceId,
                referenceType
            )
        );
    }

    // El premio se gasta primero y nunca supera el saldo; al cubrir la deuda, el monedero se descongela solo.
    private void SettleBalanceRules(MovementType movement, long deltaPosted)
    {
        if (movement is MovementType.Reward or MovementType.RewardReversal or MovementType.Consume)
            RewardMicros += deltaPosted;
        RewardMicros = Math.Clamp(RewardMicros, 0, Math.Max(0, PostedMicros));

        if (FrozenForNegativeBalance && ShortfallMicros == 0)
        {
            Status = WalletStatus.Active;
            FrozenForNegativeBalance = false;
        }
    }

    // Un aviso por unidad de trabajo: la liquidación consume y libera, pero el saldo cambió una vez.
    private void RaiseBalanceChanged(MovementType movement)
    {
        if (!DomainEvents.OfType<WalletBalanceChangedDomainEvent>().Any())
            AddDomainEvent(new WalletBalanceChangedDomainEvent(Id, TenantId, movement, UpdatedAtUtc));
    }
}
