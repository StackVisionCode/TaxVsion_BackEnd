using BuildingBlocks.Common;
using BuildingBlocks.Messaging;
using BuildingBlocks.Messaging.PaymentIntegrationEvents;
using BuildingBlocks.Persistence;
using Microsoft.Extensions.Logging;
using TaxVision.Wallet.Application.Wallet.Abstractions;
using TaxVision.Wallet.Domain.ValueObjects;
using TaxVision.Wallet.Domain.Wallet;

namespace TaxVision.Wallet.Application.Wallet.Consumers;

/// <summary>
/// PW-09: el pago de una recarga se reembolsó o se disputó, así que lo acreditado se descuenta del saldo (si queda
/// negativo, el dominio congela el monedero). PaymentApp publica estos eventos para todos sus cobros: un pago que no
/// financió una recarga se ignora. Repetir el evento no descuenta dos veces.
/// </summary>
public static class WalletFundingReversalConsumer
{
    private const string Source = "PaymentApp";
    private const long MicrosPerCent = 10_000;

    public static async Task Handle(
        PaymentRefundedIntegrationEvent evt,
        IWalletRepository wallets,
        IUnitOfWork unitOfWork,
        ICorrelationContext correlation,
        ILogger<FundingCredit> logger,
        CancellationToken ct
    )
    {
        using (Push(correlation, evt))
        {
            if (await FindCreditAsync(evt, wallets, ct) is not { } credit)
                return;

            var change = -credit.ApplyRefund(evt.CumulativeRefundedAmountCents * MicrosPerCent);
            var key = $"funding-refund:{credit.SaaSPaymentId:N}:{evt.CumulativeRefundedAmountCents}";
            await ApplyAsync(credit, evt.AggregateId, change, key, wallets, unitOfWork, logger, ct);
        }
    }

    public static async Task Handle(
        PaymentChargebackChangedIntegrationEvent evt,
        IWalletRepository wallets,
        IUnitOfWork unitOfWork,
        ICorrelationContext correlation,
        ILogger<FundingCredit> logger,
        CancellationToken ct
    )
    {
        using (Push(correlation, evt))
        {
            if (await FindCreditAsync(evt, wallets, ct) is not { } credit)
                return;

            var change = credit.ApplyDispute(evt.DisputeStatus == "won", evt.DisputeVersion);
            var key = $"funding-dispute:{credit.SaaSPaymentId:N}:{evt.DisputeVersion}";
            await ApplyAsync(credit, evt.AggregateId, change, key, wallets, unitOfWork, logger, ct);
        }
    }

    private static async Task<FundingCredit?> FindCreditAsync(
        PaymentLifecycleIntegrationEvent evt,
        IWalletRepository wallets,
        CancellationToken ct
    )
    {
        if (evt.PaymentSource != Source)
            return null;

        var credit = await wallets.GetFundingCreditAsync(Source, evt.PaymentId, ct);
        if (credit is not null)
            return credit;

        // El pago es de una recarga que todavía no se acredita (AggregateId = id de la orden): se espera al crédito.
        var topUp = await wallets.GetTopUpReadOnlyAsync(evt.TenantId, evt.AggregateId, ct);
        return topUp is { Status: WalletTopUpStatus.Pending }
            ? throw new DependencyNotReadyException("WalletTopUp", $"credit of top-up {topUp.Id}")
            : null;
    }

    private static async Task ApplyAsync(
        FundingCredit credit,
        Guid topUpId,
        long changeMicros,
        string operationKey,
        IWalletRepository wallets,
        IUnitOfWork unitOfWork,
        ILogger<FundingCredit> logger,
        CancellationToken ct
    )
    {
        if (changeMicros == 0)
        {
            await unitOfWork.SaveChangesAsync(ct);
            return;
        }

        var wallet =
            await wallets.GetByTenantAsync(credit.TenantId, Domain.Wallet.Wallet.DefaultCurrency, ct)
            ?? throw new InvalidOperationException($"Tenant {credit.TenantId} has a funding credit but no wallet.");
        var amount = WalletMoney.Create(Math.Abs(changeMicros), wallet.Currency).Value;
        var entry =
            changeMicros < 0
                ? wallet.ReverseFunding(amount, operationKey, topUpId, WalletTopUp.ReferenceType)
                : wallet.RestoreFunding(amount, operationKey, topUpId, WalletTopUp.ReferenceType);
        if (entry.IsFailure)
            throw new InvalidOperationException($"Funding reversal {operationKey} rejected: {entry.Error.Code}");

        await wallets.AddLedgerEntryAsync(entry.Value, ct);
        await unitOfWork.SaveChangesAsync(ct);
        logger.LogWarning(
            "Top-up payment {SaaSPaymentId} of tenant {TenantId} reversed: balance changed {Micros} micros, wallet is {Status}.",
            credit.SaaSPaymentId,
            credit.TenantId,
            changeMicros,
            wallet.Status
        );
    }

    private static IDisposable Push(ICorrelationContext correlation, PaymentLifecycleIntegrationEvent evt) =>
        correlation.Push(string.IsNullOrWhiteSpace(evt.CorrelationId) ? evt.EventId.ToString("N") : evt.CorrelationId!);
}
