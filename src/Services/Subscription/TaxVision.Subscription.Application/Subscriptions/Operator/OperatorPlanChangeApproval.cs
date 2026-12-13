using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using TaxVision.Subscription.Application.Abstractions;
using TaxVision.Subscription.Application.Subscriptions.Commands.ChangePlan;
using TaxVision.Subscription.Domain.Subscriptions;
using Wolverine;
using Wolverine.Attributes;

namespace TaxVision.Subscription.Application.Subscriptions.Operator;

/// <summary>PW-05: el cambio que propuso un operador, como lo ve el administrador de la oficina.</summary>
public sealed record OperatorPlanChangeProposalResponse(
    Guid Id,
    string PlanCode,
    string PlanName,
    string BillingCycle,
    string Direction,
    long AmountCents,
    string Currency,
    bool ChargedNow,
    DateTime? EffectiveAtUtc,
    string Reason,
    DateTime CreatedAtUtc,
    DateTime ExpiresAtUtc
)
{
    public static OperatorPlanChangeProposalResponse From(OperatorPlanChangeProposal proposal) =>
        new(
            proposal.Id,
            proposal.PlanCode,
            proposal.PlanName,
            proposal.BillingCycle,
            proposal.Direction,
            proposal.AmountCents,
            proposal.Currency,
            proposal.ChargedNow,
            proposal.EffectiveAtUtc,
            proposal.Reason,
            proposal.CreatedAtUtc,
            proposal.ExpiresAtUtc
        );
}

public sealed record GetOperatorPlanChangeProposalQuery(Guid TenantId);

/// <summary>La propuesta abierta (pendiente y en plazo) de la oficina, o null.</summary>
public static class GetOperatorPlanChangeProposalHandler
{
    public static async Task<OperatorPlanChangeProposalResponse?> Handle(
        GetOperatorPlanChangeProposalQuery query,
        IOperatorPlanChangeProposalRepository proposals,
        CancellationToken ct
    )
    {
        var nowUtc = DateTime.UtcNow;
        var open = (await proposals.ListPendingAsync(query.TenantId, ct))
            .Where(proposal => proposal.IsOpen(nowUtc))
            .MaxBy(proposal => proposal.CreatedAtUtc);
        return open is null ? null : OperatorPlanChangeProposalResponse.From(open);
    }
}

/// <summary>
/// El administrador aprueba. Con <c>SuccessUrl</c>/<c>CancelUrl</c> el upgrade se paga por checkout; sin ellas, con la
/// tarjeta guardada, igual que el cambio que pide la oficina.
/// </summary>
public sealed record ApproveOperatorPlanChangeCommand(
    Guid TenantId,
    Guid ProposalId,
    Guid UserId,
    string? PayerEmail = null,
    string? SuccessUrl = null,
    string? CancelUrl = null
);

public sealed record RejectOperatorPlanChangeCommand(Guid TenantId, Guid ProposalId, Guid UserId);

/// <summary>Paso 1 de la aprobación: marca la propuesta aprobada en su transacción (una sola aprobación gana).</summary>
public sealed record ClaimOperatorPlanChangeCommand(Guid TenantId, Guid ProposalId, Guid UserId);

/// <summary>El cobro no salió: la propuesta vuelve a quedar pendiente.</summary>
public sealed record ReopenOperatorPlanChangeCommand(Guid TenantId, Guid ProposalId);

public static class OperatorPlanChangeErrors
{
    public static readonly Error NotFound = new(
        "Subscription.OperatorPlanChangeNotFound",
        "There is no plan change waiting for approval."
    );

    public static readonly Error Stale = new(
        "Subscription.OperatorPlanChangeStale",
        "The price or your subscription changed since this plan change was proposed. Ask TaxOffix to propose it again."
    );
}

public static class ClaimOperatorPlanChangeHandler
{
    public static async Task<Result> Handle(
        ClaimOperatorPlanChangeCommand command,
        IOperatorPlanChangeProposalRepository proposals,
        IUnitOfWork unitOfWork,
        CancellationToken ct
    )
    {
        var proposal = await proposals.GetAsync(command.TenantId, command.ProposalId, ct);
        if (proposal is null)
            return Result.Failure(OperatorPlanChangeErrors.NotFound);

        var approved = proposal.Approve(command.UserId, DateTime.UtcNow);
        // Vencida también se guarda: queda vencida y no se cobra.
        await unitOfWork.SaveChangesAsync(ct);
        return approved;
    }
}

public static class ReopenOperatorPlanChangeHandler
{
    public static async Task Handle(
        ReopenOperatorPlanChangeCommand command,
        IOperatorPlanChangeProposalRepository proposals,
        IUnitOfWork unitOfWork,
        CancellationToken ct
    )
    {
        var proposal = await proposals.GetAsync(command.TenantId, command.ProposalId, ct);
        if (proposal is null)
            return;
        proposal.Reopen();
        await unitOfWork.SaveChangesAsync(ct);
    }
}

public static class RejectOperatorPlanChangeHandler
{
    public static async Task<Result> Handle(
        RejectOperatorPlanChangeCommand command,
        IOperatorPlanChangeProposalRepository proposals,
        IUnitOfWork unitOfWork,
        CancellationToken ct
    )
    {
        var proposal = await proposals.GetAsync(command.TenantId, command.ProposalId, ct);
        if (proposal is null)
            return Result.Failure(OperatorPlanChangeErrors.NotFound);

        var rejected = proposal.Reject(command.UserId, DateTime.UtcNow);
        await unitOfWork.SaveChangesAsync(ct);
        return rejected;
    }
}

/// <summary>
/// Orquesta sin transacción: revisa que el cobro siga siendo el que vio la oficina, marca la propuesta aprobada y
/// corre el MISMO cambio de plan que pide la oficina, a nombre del administrador. Si el cambio falla, la propuesta
/// vuelve a quedar pendiente.
/// </summary>
public static class ApproveOperatorPlanChangeHandler
{
    [NonTransactional]
    public static async Task<Result<ChangePlanResult>> Handle(
        ApproveOperatorPlanChangeCommand command,
        IOperatorPlanChangeProposalRepository proposals,
        OperatorPlanChangePreviewer previewer,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var nowUtc = DateTime.UtcNow;
        var proposal = await proposals.GetAsync(command.TenantId, command.ProposalId, ct);
        if (proposal is null)
            return Result.Failure<ChangePlanResult>(OperatorPlanChangeErrors.NotFound);

        if (proposal.IsOpen(nowUtc))
        {
            var preview = await previewer.PreviewAsync(
                command.TenantId,
                proposal.PlanCode,
                proposal.BillingCycle,
                nowUtc,
                ct
            );
            if (preview.IsFailure)
                return Result.Failure<ChangePlanResult>(preview.Error);
            var change = preview.Value.Change;
            if (change.Blocked)
                return Result.Failure<ChangePlanResult>(
                    new Error(
                        change.BlockedReason ?? "Subscription.PlanChangeBlocked",
                        change.BlockedMessage ?? "The office does not fit in the target plan."
                    )
                );
            if (
                change.AmountCents != proposal.AmountCents
                || change.Currency != proposal.Currency
                || change.Direction != proposal.Direction
            )
                return Result.Failure<ChangePlanResult>(OperatorPlanChangeErrors.Stale);
        }

        var claimed = await bus.InvokeAsync<Result>(
            new ClaimOperatorPlanChangeCommand(command.TenantId, command.ProposalId, command.UserId),
            ct
        );
        if (claimed.IsFailure)
            return Result.Failure<ChangePlanResult>(claimed.Error);

        var changed = await bus.InvokeAsync<Result<ChangePlanResult>>(
            new ChangePlanCommand(
                command.TenantId,
                proposal.PlanCode,
                proposal.BillingCycle,
                command.UserId,
                command.PayerEmail,
                command.SuccessUrl,
                command.CancelUrl
            ),
            ct
        );
        if (changed.IsFailure)
            await bus.InvokeAsync(new ReopenOperatorPlanChangeCommand(command.TenantId, command.ProposalId), ct);
        return changed;
    }
}
