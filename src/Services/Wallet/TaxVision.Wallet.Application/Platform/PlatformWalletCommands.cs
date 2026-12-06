using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Platform.OperatorAudit;
using BuildingBlocks.Results;
using TaxVision.Wallet.Application.Wallet.Abstractions;
using TaxVision.Wallet.Domain.Platform;
using TaxVision.Wallet.Domain.ValueObjects;
using TaxVision.Wallet.Domain.Wallet;
using Wolverine;

namespace TaxVision.Wallet.Application.Platform;

/// <summary>
/// Abono (+) o débito (−) manual del operador en micros. Queda como asiento <see cref="MovementType.Adjustment"/>
/// del ledger (inmutable); la clave de idempotencia es la clave de operación del asiento.
/// </summary>
public sealed record AdjustWalletByOperatorCommand(
    Guid TenantId,
    Guid OperatorUserId,
    long AmountMicros,
    string? Reason,
    string? IdempotencyKey,
    PlatformOperatorStamp? Operator = null
);

public static class AdjustWalletByOperatorHandler
{
    public static async Task<Result<PlatformWalletAdjustmentView>> Handle(
        AdjustWalletByOperatorCommand command,
        IWalletRepository wallets,
        IWalletPlatformSettingsRepository platformSettings,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var reason = PlatformReason.Create(command.Reason);
        if (reason.IsFailure)
            return Result.Failure<PlatformWalletAdjustmentView>(reason.Error);

        var key = command.IdempotencyKey?.Trim() ?? string.Empty;
        if (key.Length is 0 or > PlatformWalletAdjustments.MaxKeyLength)
            return Result.Failure<PlatformWalletAdjustmentView>(PlatformWalletErrors.IdempotencyKeyRequired);
        if (command.TenantId == Guid.Empty)
            return Result.Failure<PlatformWalletAdjustmentView>(WalletErrors.TenantRequired);
        if (command.AmountMicros == 0)
            return Result.Failure<PlatformWalletAdjustmentView>(PlatformWalletErrors.AmountRequired);

        var settings = await platformSettings.GetAsync(ct) ?? WalletPlatformSettings.Defaults();
        var withinLimit = settings.EnsureWithinAdjustmentLimit(command.AmountMicros);
        if (withinLimit.IsFailure)
            return Result.Failure<PlatformWalletAdjustmentView>(withinLimit.Error);

        var operationKey = PlatformWalletAdjustments.OperationKey(key);
        var existing = await wallets.GetLedgerEntryByOperationKeyAsync(command.TenantId, operationKey, ct);
        if (existing is not null)
            return existing.DeltaPostedMicros == command.AmountMicros
                ? Result.Success(PlatformWalletAdjustmentView.From(existing, wasReplay: true))
                : Result.Failure<PlatformWalletAdjustmentView>(PlatformWalletErrors.AdjustmentConflict);

        var currency = Domain.Wallet.Wallet.DefaultCurrency;
        var wallet = await wallets.GetByTenantAsync(command.TenantId, currency, ct);
        // Sin monedero no hay saldo que debitar.
        if (wallet is null && command.AmountMicros < 0)
            return Result.Failure<PlatformWalletAdjustmentView>(WalletErrors.InsufficientFunds);

        var postedBefore = wallet?.PostedMicros ?? 0;
        var availableBefore = wallet?.AvailableMicros ?? 0;
        var operatorAudit = WalletOperatorAudit.Build(
            command.Operator,
            WalletOperatorAudit.WalletAdjusted,
            WalletOperatorAudit.WalletResource,
            command.TenantId.ToString(),
            targetTenantId: command.TenantId,
            before: new { postedMicros = postedBefore, availableMicros = availableBefore },
            after: new
            {
                amountMicros = command.AmountMicros,
                postedMicros = postedBefore + command.AmountMicros,
                availableMicros = availableBefore + command.AmountMicros,
            },
            reason: reason.Value.Value
        );
        if (operatorAudit.IsFailure)
            return Result.Failure<PlatformWalletAdjustmentView>(operatorAudit.Error);

        if (wallet is null)
        {
            var created = Domain.Wallet.Wallet.Create(command.TenantId, currency);
            if (created.IsFailure)
                return Result.Failure<PlatformWalletAdjustmentView>(created.Error);
            wallet = created.Value;
            await wallets.AddAsync(wallet, ct);
        }

        var money = WalletMoney.Create(command.AmountMicros, currency);
        if (money.IsFailure)
            return Result.Failure<PlatformWalletAdjustmentView>(money.Error);

        // El dominio rechaza el débito que dejaría el disponible bajo cero.
        var adjusted = wallet.Adjust(money.Value, operationKey, referenceType: PlatformWalletAdjustments.ReferenceType);
        if (adjusted.IsFailure)
            return Result.Failure<PlatformWalletAdjustmentView>(adjusted.Error);

        await wallets.AddLedgerEntryAsync(adjusted.Value, ct);
        await unitOfWork.SaveChangesAsync(ct);
        await WalletOperatorAudit.PublishAsync(bus, operatorAudit.Value);

        return Result.Success(PlatformWalletAdjustmentView.From(adjusted.Value, wasReplay: false));
    }
}

/// <summary>Congela (bloquea reservas nuevas) o descongela el monedero de una oficina.</summary>
public sealed record SetWalletFrozenByOperatorCommand(
    Guid TenantId,
    bool Frozen,
    string? Reason,
    PlatformOperatorStamp? Operator = null
);

public static class SetWalletFrozenByOperatorHandler
{
    public static async Task<Result<PlatformWalletView>> Handle(
        SetWalletFrozenByOperatorCommand command,
        IWalletRepository wallets,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var reason = PlatformReason.Create(command.Reason);
        if (reason.IsFailure)
            return Result.Failure<PlatformWalletView>(reason.Error);
        if (command.TenantId == Guid.Empty)
            return Result.Failure<PlatformWalletView>(WalletErrors.TenantRequired);

        var wallet = await wallets.GetByTenantAsync(command.TenantId, Domain.Wallet.Wallet.DefaultCurrency, ct);
        if (wallet is null && !command.Frozen)
            return Result.Failure<PlatformWalletView>(WalletErrors.NotFound);

        var operatorAudit = WalletOperatorAudit.Build(
            command.Operator,
            command.Frozen ? WalletOperatorAudit.WalletFrozen : WalletOperatorAudit.WalletUnfrozen,
            WalletOperatorAudit.WalletResource,
            command.TenantId.ToString(),
            targetTenantId: command.TenantId,
            before: new { status = (wallet?.Status ?? WalletStatus.Active).ToString() },
            after: new { status = (command.Frozen ? WalletStatus.Frozen : WalletStatus.Active).ToString() },
            reason: reason.Value.Value
        );
        if (operatorAudit.IsFailure)
            return Result.Failure<PlatformWalletView>(operatorAudit.Error);

        // Congelar una oficina sin monedero lo crea congelado: no podrá gastar cuando recargue.
        if (wallet is null)
        {
            var created = Domain.Wallet.Wallet.Create(command.TenantId);
            if (created.IsFailure)
                return Result.Failure<PlatformWalletView>(created.Error);
            wallet = created.Value;
            await wallets.AddAsync(wallet, ct);
        }

        var changed = command.Frozen ? wallet.Freeze() : wallet.Unfreeze();
        if (changed.IsFailure)
            return Result.Failure<PlatformWalletView>(changed.Error);

        await unitOfWork.SaveChangesAsync(ct);
        await WalletOperatorAudit.PublishAsync(bus, operatorAudit.Value);
        return Result.Success(PlatformWalletView.From(command.TenantId, wallet));
    }
}

/// <summary>Cambia el tope por ajuste manual (fila única de plataforma).</summary>
public sealed record UpdateWalletPlatformSettingsCommand(
    Guid OperatorUserId,
    long MaxAdjustmentMicros,
    string? Reason,
    PlatformOperatorStamp? Operator = null
);

public static class UpdateWalletPlatformSettingsHandler
{
    public static async Task<Result<WalletPlatformSettingsView>> Handle(
        UpdateWalletPlatformSettingsCommand command,
        IWalletPlatformSettingsRepository repository,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        TimeProvider clock,
        CancellationToken ct
    )
    {
        var reason = PlatformReason.Create(command.Reason);
        if (reason.IsFailure)
            return Result.Failure<WalletPlatformSettingsView>(reason.Error);

        var settings = await repository.GetForUpdateAsync(ct);
        var isNew = settings is null;
        settings ??= WalletPlatformSettings.Defaults();

        var operatorAudit = WalletOperatorAudit.Build(
            command.Operator,
            WalletOperatorAudit.PlatformSettingsUpdated,
            WalletOperatorAudit.PlatformSettingsResource,
            WalletPlatformSettings.SingletonId.ToString(),
            before: new { maxAdjustmentMicros = settings.MaxAdjustmentMicros },
            after: new { maxAdjustmentMicros = command.MaxAdjustmentMicros },
            reason: reason.Value.Value
        );
        if (operatorAudit.IsFailure)
            return Result.Failure<WalletPlatformSettingsView>(operatorAudit.Error);

        var updated = settings.Update(
            command.MaxAdjustmentMicros,
            command.OperatorUserId,
            clock.GetUtcNow().UtcDateTime
        );
        if (updated.IsFailure)
            return Result.Failure<WalletPlatformSettingsView>(updated.Error);

        if (isNew)
            await repository.AddAsync(settings, ct);
        await unitOfWork.SaveChangesAsync(ct);
        await WalletOperatorAudit.PublishAsync(bus, operatorAudit.Value);
        return Result.Success(WalletPlatformSettingsView.From(settings));
    }
}
