using System.Security.Cryptography;
using System.Text;
using BuildingBlocks.Common;
using BuildingBlocks.Persistence;
using BuildingBlocks.Platform.OperatorAudit;
using BuildingBlocks.Results;
using TaxVision.PaymentClient.Application.Abstractions;
using TaxVision.PaymentClient.Application.Common;
using TaxVision.PaymentClient.Application.Platform;
using TaxVision.PaymentClient.Application.TenantPayments.Common;
using TaxVision.PaymentClient.Domain.Audit;
using TaxVision.PaymentClient.Domain.TenantPayments;
using Wolverine;

namespace TaxVision.PaymentClient.Application.Admin.Commands.RepublishTenantPaymentSucceeded;

public static class RepublishTenantPaymentSucceededHandler
{
    public const int MaxIds = 500;
    public const int MaxIdempotencyKeyLength = 64;

    public static async Task<Result<RepublishTenantPaymentSucceededResponse>> Handle(
        RepublishTenantPaymentSucceededCommand command,
        ITenantPaymentRepository payments,
        IPaymentAuditLogWriter audit,
        IRepublishLedger ledger,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        ICorrelationContext correlation,
        CancellationToken ct
    )
    {
        var ids = command.TenantPaymentIds.Distinct().ToList();
        if (ids.Count == 0)
            return Result.Failure<RepublishTenantPaymentSucceededResponse>(
                new Error("Republish.NoIds", "At least one TenantPaymentId is required.")
            );
        if (ids.Count > MaxIds)
            return Result.Failure<RepublishTenantPaymentSucceededResponse>(
                new Error("Republish.TooManyIds", $"At most {MaxIds} TenantPaymentIds per call.")
            );

        // Ejecutar escribe: motivo 10–500 y, si viene la clave, la misma petición no se repite.
        string? reason = null;
        Guid? causationId = null;
        if (!command.DryRun)
        {
            var parsed = PlatformReason.Create(command.Reason);
            if (parsed.IsFailure)
                return Result.Failure<RepublishTenantPaymentSucceededResponse>(parsed.Error);
            reason = parsed.Value.Value;

            if (!string.IsNullOrWhiteSpace(command.IdempotencyKey))
            {
                if (command.IdempotencyKey.Trim().Length > MaxIdempotencyKeyLength)
                    return Result.Failure<RepublishTenantPaymentSucceededResponse>(
                        new Error(
                            "Republish.InvalidIdempotencyKey",
                            $"Idempotency-Key must be at most {MaxIdempotencyKeyLength} characters."
                        )
                    );
                causationId = CausationFor(command.ActorUserId, command.IdempotencyKey.Trim());
                var previous = await ledger.FindRepublishedAsync(causationId.Value, ct);
                if (previous.Count > 0)
                    return Result.Success(new RepublishTenantPaymentSucceededResponse(false, previous, []));
            }
        }

        var found = (await payments.GetByIdsAcrossTenantsAsync(ids, ct)).ToDictionary(p => p.Id);
        var eligible = new List<TenantPayment>();
        var skipped = new List<SkippedTenantPayment>();
        foreach (var id in ids)
        {
            if (!found.TryGetValue(id, out var payment))
                skipped.Add(new SkippedTenantPayment(id, "NotFound"));
            else if (payment.Status is PaymentStatus.Succeeded or PaymentStatus.PartiallyRefunded)
                eligible.Add(payment);
            else
                skipped.Add(new SkippedTenantPayment(id, payment.Status.ToString()));
        }

        var republished = eligible.Select(p => p.Id).ToList();
        if (command.DryRun)
            return Result.Success(new RepublishTenantPaymentSucceededResponse(true, republished, skipped));

        var nowUtc = DateTime.UtcNow;
        foreach (var payment in eligible)
            await AuditEntryFactory.AppendAsync(
                audit,
                payment.TenantId,
                nameof(TenantPayment),
                payment.Id,
                PaymentAuditAction.TenantPaymentSignalRepublished,
                command.ActorUserId,
                correlation.CorrelationId,
                before: (object?)null,
                after: new { payment.Status, payment.PaidAtUtc },
                reason,
                nowUtc,
                ct,
                causationId
            );

        // Operación masiva: un solo registro de operador con los conteos.
        var tenants = eligible.Select(p => p.TenantId).Distinct().ToList();
        var operatorAudit = PaymentClientOperatorAudit.Build(
            command.Operator,
            PaymentClientOperatorAudit.SucceededSignalRepublished,
            PaymentClientOperatorAudit.TenantPaymentResource,
            republished.Count == 1 ? republished[0].ToString() : "bulk",
            targetTenantId: tenants.Count == 1 ? tenants[0] : null,
            after: new
            {
                republished = republished.Count,
                skipped = skipped.Count,
                tenants = tenants.Count,
            },
            reason: reason
        );
        if (operatorAudit.IsFailure)
            return Result.Failure<RepublishTenantPaymentSucceededResponse>(operatorAudit.Error);

        // Guardar la auditoría antes de publicar.
        await unitOfWork.SaveChangesAsync(ct);
        await PaymentClientOperatorAudit.PublishAsync(bus, operatorAudit.Value);
        foreach (var payment in eligible)
            await bus.PublishAsync(
                TenantPaymentSucceededSignal.Build(payment, payment.PaidAtUtc ?? nowUtc, correlation.CorrelationId)
            );

        return Result.Success(new RepublishTenantPaymentSucceededResponse(false, republished, skipped));
    }

    // Causa estable por operador y clave: deja la marca en la auditoría propia de cada pago republicado.
    private static Guid CausationFor(Guid actorUserId, string idempotencyKey)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"republish-succeeded:{actorUserId:N}:{idempotencyKey}"));
        return new Guid(hash.AsSpan(0, 16));
    }
}
