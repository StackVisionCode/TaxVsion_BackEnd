using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Unicode;
using BuildingBlocks.Common;
using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Application.Platform;
using TaxVision.Auth.Domain.Audit;
using TaxVision.Auth.Domain.Tenants;
using Wolverine;

namespace TaxVision.Auth.Application.Tenants.ClosedOfficePortal;

/// <summary>CP-09 (D-91): el plazo vigente de descarga del portal tras el cierre (la consola lo muestra).</summary>
public sealed record GetClosedOfficePortalPolicyQuery;

/// <summary>PlatformAdmin cambia los días de descarga del portal tras el cierre. Exige motivo.</summary>
public sealed record UpdateClosedOfficePortalPolicyCommand(
    int DownloadDays,
    string Reason,
    Guid ActorUserId,
    PlatformOperatorStamp? Operator = null
);

public sealed record ClosedOfficePortalPolicyView(
    int DownloadDays,
    int MinDownloadDays,
    int MaxDownloadDays,
    DateTime UpdatedAtUtc
)
{
    public static ClosedOfficePortalPolicyView From(ClosedOfficePortalPolicy policy) =>
        new(
            policy.DownloadDays,
            ClosedOfficePortalPolicy.MinDownloadDays,
            ClosedOfficePortalPolicy.MaxDownloadDays,
            policy.UpdatedAtUtc
        );
}

public static class GetClosedOfficePortalPolicyHandler
{
    public static async Task<Result<ClosedOfficePortalPolicyView>> Handle(
        GetClosedOfficePortalPolicyQuery query,
        IClosedOfficePortalPolicyRepository policies,
        CancellationToken ct
    )
    {
        var policy = await policies.GetAsync(ct) ?? ClosedOfficePortalPolicy.CreateDefault(DateTime.UtcNow);
        return Result.Success(ClosedOfficePortalPolicyView.From(policy));
    }
}

/// <summary>Valida con el dominio y guarda la política con su auditoría en la misma transacción; publica después.</summary>
public static class UpdateClosedOfficePortalPolicyHandler
{
    // El motivo se guarda legible (con tildes), no escapado.
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Encoder = JavaScriptEncoder.Create(UnicodeRanges.All),
    };

    public static async Task<Result<ClosedOfficePortalPolicyView>> Handle(
        UpdateClosedOfficePortalPolicyCommand command,
        IClosedOfficePortalPolicyRepository policies,
        IAuthAuditWriter audit,
        IRequestContext request,
        ICorrelationContext correlation,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var nowUtc = DateTime.UtcNow;
        var policy = await policies.GetAsync(ct);
        var isNew = policy is null;
        policy ??= ClosedOfficePortalPolicy.CreateDefault(nowUtc);
        var before = policy.DownloadDays;

        var changed = policy.Change(command.DownloadDays, command.Reason, command.ActorUserId, nowUtc);
        if (changed.IsFailure)
            return Result.Failure<ClosedOfficePortalPolicyView>(changed.Error);

        if (isNew)
            await policies.AddAsync(policy, ct);

        var operatorAudit = AuthOperatorAudit.Build(
            command.Operator,
            new PlatformOperatorAction(
                AuthOperatorAudit.ClosedOfficePortalPolicyUpdated,
                nameof(ClosedOfficePortalPolicy),
                "closed-office-portal-policy"
            )
            {
                Reason = AuthOperatorAudit.ReasonOf(command.Reason),
                Before = new { DownloadDays = before },
                After = new { policy.DownloadDays },
            }
        );
        if (operatorAudit.IsFailure)
            return Result.Failure<ClosedOfficePortalPolicyView>(operatorAudit.Error);

        await audit.AddAsync(
            AuthAuditLog.Record(
                Guid.Empty,
                command.ActorUserId,
                AuthAuditAction.ClosedOfficePortalPolicyUpdated,
                true,
                request.IpAddress,
                request.UserAgent,
                correlation.CorrelationId,
                targetType: nameof(ClosedOfficePortalPolicy),
                detailsJson: JsonSerializer.Serialize(
                    new
                    {
                        reason = command.Reason.Trim(),
                        before = new { downloadDays = before },
                        after = new { downloadDays = policy.DownloadDays },
                    },
                    Json
                )
            ),
            ct
        );
        await unitOfWork.SaveChangesAsync(ct);
        await AuthOperatorAudit.PublishAsync(bus, operatorAudit.Value);
        return Result.Success(ClosedOfficePortalPolicyView.From(policy));
    }
}
