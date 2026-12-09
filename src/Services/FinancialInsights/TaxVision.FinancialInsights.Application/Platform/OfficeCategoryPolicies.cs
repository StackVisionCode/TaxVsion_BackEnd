using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Platform.OperatorAudit;
using BuildingBlocks.Results;
using TaxVision.FinancialInsights.Domain.Platform;
using Wolverine;

namespace TaxVision.FinancialInsights.Application.Platform;

/// <summary>Tope de categorías propias por oficina (una fila, sin oficina).</summary>
public interface IOfficeCategoryPolicyRepository
{
    Task<OfficeCategoryPolicy?> FindAsync(CancellationToken ct);

    Task AddAsync(OfficeCategoryPolicy policy, CancellationToken ct);
}

public sealed record OfficeCategoryPolicyView(int Limit, int MaxLimit, DateTime? UpdatedAtUtc);

public sealed record GetOfficeCategoryPolicyQuery;

/// <summary>El operador cambia cuántas categorías propias puede tener cada oficina. Siempre con motivo.</summary>
public sealed record SetOfficeCategoryLimitCommand(
    int Limit,
    string? Reason,
    Guid ActorUserId,
    PlatformOperatorStamp? Operator = null
);

public static class GetOfficeCategoryPolicyHandler
{
    public static async Task<OfficeCategoryPolicyView> Handle(
        GetOfficeCategoryPolicyQuery _,
        IOfficeCategoryPolicyRepository policies,
        CancellationToken ct
    ) => OfficeCategoryPolicyViews.From(await policies.FindAsync(ct));
}

public static class OfficeCategoryPolicyViews
{
    /// <summary>Sin fila rige el valor inicial.</summary>
    public static OfficeCategoryPolicyView From(OfficeCategoryPolicy? policy) =>
        new(policy?.Limit ?? OfficeCategoryPolicy.DefaultLimit, OfficeCategoryPolicy.MaxLimit, policy?.UpdatedAtUtc);
}

public static class SetOfficeCategoryLimitHandler
{
    public static async Task<Result<OfficeCategoryPolicyView>> Handle(
        SetOfficeCategoryLimitCommand command,
        IOfficeCategoryPolicyRepository policies,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        TimeProvider clock,
        CancellationToken ct
    )
    {
        // Se valida antes de tocar nada: Wolverine guarda el DbContext aunque el handler falle.
        var reason = PlatformReason.Create(command.Reason);
        if (reason.IsFailure)
            return Result.Failure<OfficeCategoryPolicyView>(reason.Error);
        if (command.ActorUserId == Guid.Empty)
            return Result.Failure<OfficeCategoryPolicyView>(OfficeCategoryPolicyErrors.ActorRequired);
        var valid = OfficeCategoryPolicy.Validate(command.Limit);
        if (valid.IsFailure)
            return Result.Failure<OfficeCategoryPolicyView>(valid.Error);

        var now = clock.GetUtcNow().UtcDateTime;
        var stored = await policies.FindAsync(ct);
        var policy = stored ?? OfficeCategoryPolicy.Initial(now);
        var before = policy.Limit;
        var changed = policy.ChangeLimit(command.Limit, command.ActorUserId, now);
        if (changed.IsFailure)
            return Result.Failure<OfficeCategoryPolicyView>(changed.Error);
        // Repetir el tope vigente no deja registro.
        if (!changed.Value)
            return Result.Success(OfficeCategoryPolicyViews.From(policy));

        // El registro del operador se arma antes de guardar y sale después.
        var audit = FinancialInsightsOperatorAudit.Build(
            command.Operator,
            FinancialInsightsOperatorAudit.OfficeCategoryLimitChanged,
            FinancialInsightsOperatorAudit.OfficeCategoryPolicyResource,
            FinancialInsightsOperatorAudit.AllTenants,
            before: new { limit = before },
            after: new { limit = policy.Limit },
            reason: reason.Value.Value
        );
        if (audit.IsFailure)
            return Result.Failure<OfficeCategoryPolicyView>(audit.Error);

        if (stored is null)
            await policies.AddAsync(policy, ct);
        await unitOfWork.SaveChangesAsync(ct);
        await FinancialInsightsOperatorAudit.PublishAsync(bus, audit.Value);
        return Result.Success(OfficeCategoryPolicyViews.From(policy));
    }
}
