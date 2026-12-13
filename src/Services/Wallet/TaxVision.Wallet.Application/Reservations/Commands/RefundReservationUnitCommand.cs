using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using Microsoft.Extensions.Logging;
using TaxVision.Wallet.Application.Reservations.Abstractions;
using TaxVision.Wallet.Application.Wallet.Abstractions;
using TaxVision.Wallet.Domain.Reservations;
using TaxVision.Wallet.Domain.ValueObjects;

namespace TaxVision.Wallet.Application.Reservations.Commands;

/// <summary>
/// PW-18 (D-39): devuelve al saldo una unidad ya cobrada de una reserva liquidada (un SMS aceptado que el proveedor
/// no entregó). <paramref name="UnitId"/> es la unidad que se devuelve (el id del mensaje): cada una vuelve una vez.
/// <paramref name="LostAtUtc"/> es cuándo se perdió: si fue antes de liquidar, no se cobró y no se devuelve.
/// </summary>
public sealed record RefundReservationUnitCommand(
    Guid TenantId,
    string ReferenceType,
    Guid ReferenceId,
    Guid UnitId,
    DateTime LostAtUtc
);

public static class RefundReservationUnitHandler
{
    public static async Task<Result> Handle(
        RefundReservationUnitCommand command,
        IReservationRepository reservations,
        IWalletRepository wallets,
        IUnitOfWork unitOfWork,
        ILogger<WalletReservation> logger,
        CancellationToken ct
    )
    {
        var opKey = $"wallet-refund:{command.ReferenceType}:{command.ReferenceId:N}:{command.UnitId:N}";
        if (await wallets.GetLedgerEntryByOperationKeyAsync(command.TenantId, opKey, ct) is not null)
            return Result.Success();

        var reservation = await reservations.GetByReferenceAsync(
            command.TenantId,
            command.ReferenceType,
            command.ReferenceId,
            ct
        );
        var wallet = await wallets.GetByTenantAsync(command.TenantId, Domain.Wallet.Wallet.DefaultCurrency, ct);
        if (reservation is null || wallet is null)
            return Result.Failure(ReservationErrors.NotFound);

        // Validar todo antes de mutar: después de tocar un agregado rastreado no se devuelve Failure.
        var micros = reservation.RefundUnits(1, command.LostAtUtc);
        if (micros.IsFailure)
            return Result.Failure(micros.Error);
        if (micros.Value == 0)
            return Result.Success();

        var amount = WalletMoney.Create(micros.Value, reservation.Currency);
        var refund = wallet.Refund(amount.Value, opKey, command.ReferenceId, command.ReferenceType);
        if (refund.IsFailure)
        {
            logger.LogError(
                "Refund of {RefType}:{RefId} unit {UnitId} failed after counting it: {Code}.",
                command.ReferenceType,
                command.ReferenceId,
                command.UnitId,
                refund.Error.Code
            );
            return Result.Failure(refund.Error);
        }

        await wallets.AddLedgerEntryAsync(refund.Value, ct);
        await unitOfWork.SaveChangesAsync(ct);
        return Result.Success();
    }
}
