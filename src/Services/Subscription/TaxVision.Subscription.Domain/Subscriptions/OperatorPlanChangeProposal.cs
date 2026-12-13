using BuildingBlocks.Domain;
using BuildingBlocks.Results;

namespace TaxVision.Subscription.Domain.Subscriptions;

public enum OperatorPlanChangeProposalStatus
{
    Pending,
    Approved,
    Rejected,
    Expired,
    Superseded,
}

/// <summary>
/// PW-05 (D-20): cambio de plan que propone un operador de plataforma. No cobra ni cambia nada hasta que un
/// administrador de la oficina lo aprueba; sin aprobación en <see cref="ApprovalWindowDays"/> días, vence.
/// Guarda lo que se le mostró a la oficina (plan, ciclo y monto) para cobrar exactamente eso.
/// </summary>
public sealed class OperatorPlanChangeProposal : TenantEntity
{
    public const int ApprovalWindowDays = 7;
    public const int MaxReasonLength = 500;

    private OperatorPlanChangeProposal() { }

    public string PlanCode { get; private set; } = default!;
    public string PlanName { get; private set; } = default!;
    public string BillingCycle { get; private set; } = default!;

    /// <summary>"Upgrade" (se cobra al aprobar) o "Downgrade" (se agenda al fin del período).</summary>
    public string Direction { get; private set; } = default!;

    public long AmountCents { get; private set; }
    public string Currency { get; private set; } = default!;
    public bool ChargedNow { get; private set; }
    public DateTime? EffectiveAtUtc { get; private set; }
    public string Reason { get; private set; } = default!;

    [UserReference(UserReferenceKind.Provenance, Note = "Operador de plataforma que propuso el cambio.")]
    public Guid ProposedByUserId { get; private set; }

    public OperatorPlanChangeProposalStatus Status { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime ExpiresAtUtc { get; private set; }
    public DateTime? DecidedAtUtc { get; private set; }

    [UserReference(UserReferenceKind.Provenance, Note = "Administrador de la oficina que aprobó o rechazó.")]
    public Guid? DecidedByUserId { get; private set; }

    public byte[] RowVersion { get; private set; } = [];

    public static readonly Error NotPending = new(
        "Subscription.OperatorPlanChangeNotPending",
        "This plan change is no longer waiting for approval."
    );

    public static readonly Error ExpiredError = new(
        "Subscription.OperatorPlanChangeExpired",
        "This plan change expired without approval. Ask TaxOffix to propose it again."
    );

    public static Result<OperatorPlanChangeProposal> Propose(
        Guid tenantId,
        string planCode,
        string planName,
        string billingCycle,
        string direction,
        long amountCents,
        string currency,
        bool chargedNow,
        DateTime? effectiveAtUtc,
        string reason,
        Guid proposedByUserId,
        DateTime nowUtc
    )
    {
        if (tenantId == Guid.Empty || string.IsNullOrWhiteSpace(planCode))
            return Result.Failure<OperatorPlanChangeProposal>(
                new Error("Subscription.OperatorPlanChangeInvalid", "The plan change needs an office and a plan.")
            );
        if (amountCents < 0)
            return Result.Failure<OperatorPlanChangeProposal>(
                new Error("Subscription.OperatorPlanChangeInvalid", "The amount cannot be negative.")
            );

        var trimmed = reason.Trim();
        var proposal = new OperatorPlanChangeProposal
        {
            PlanCode = planCode,
            PlanName = planName,
            BillingCycle = billingCycle,
            Direction = direction,
            AmountCents = amountCents,
            Currency = currency,
            ChargedNow = chargedNow,
            EffectiveAtUtc = effectiveAtUtc,
            Reason = trimmed.Length > MaxReasonLength ? trimmed[..MaxReasonLength] : trimmed,
            ProposedByUserId = proposedByUserId,
            Status = OperatorPlanChangeProposalStatus.Pending,
            CreatedAtUtc = nowUtc,
            ExpiresAtUtc = nowUtc.AddDays(ApprovalWindowDays),
        };
        proposal.SetTenant(tenantId);
        return Result.Success(proposal);
    }

    /// <summary>Pendiente y dentro del plazo.</summary>
    public bool IsOpen(DateTime nowUtc) => Status == OperatorPlanChangeProposalStatus.Pending && nowUtc < ExpiresAtUtc;

    /// <summary>La aprueba un administrador: desde acá se cobra. Vencida, queda vencida y no se cobra.</summary>
    public Result Approve(Guid userId, DateTime nowUtc)
    {
        var open = EnsureOpen(nowUtc);
        if (open.IsFailure)
            return open;

        Decide(OperatorPlanChangeProposalStatus.Approved, userId, nowUtc);
        return Result.Success();
    }

    /// <summary>El cobro no salió: vuelve a quedar pendiente si sigue en plazo.</summary>
    public void Reopen()
    {
        if (Status != OperatorPlanChangeProposalStatus.Approved)
            return;
        Status = OperatorPlanChangeProposalStatus.Pending;
        DecidedAtUtc = null;
        DecidedByUserId = null;
    }

    public Result Reject(Guid userId, DateTime nowUtc)
    {
        var open = EnsureOpen(nowUtc);
        if (open.IsFailure)
            return open;

        Decide(OperatorPlanChangeProposalStatus.Rejected, userId, nowUtc);
        return Result.Success();
    }

    /// <summary>Otra propuesta del operador la reemplaza.</summary>
    public void Supersede(DateTime nowUtc)
    {
        if (Status == OperatorPlanChangeProposalStatus.Pending)
            Decide(OperatorPlanChangeProposalStatus.Superseded, null, nowUtc);
    }

    private Result EnsureOpen(DateTime nowUtc)
    {
        if (Status != OperatorPlanChangeProposalStatus.Pending)
            return Result.Failure(NotPending);
        if (nowUtc < ExpiresAtUtc)
            return Result.Success();

        Decide(OperatorPlanChangeProposalStatus.Expired, null, nowUtc);
        return Result.Failure(ExpiredError);
    }

    private void Decide(OperatorPlanChangeProposalStatus status, Guid? userId, DateTime nowUtc)
    {
        Status = status;
        DecidedAtUtc = nowUtc;
        DecidedByUserId = userId;
    }
}
