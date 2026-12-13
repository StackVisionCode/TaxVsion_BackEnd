using System.Net;
using System.Security.Claims;
using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Platform.OperatorAudit;
using BuildingBlocks.Results;
using BuildingBlocks.Tenancy;
using Wolverine;

namespace BuildingBlocks.Messaging.PlatformIntegrationEvents;

/// <summary>Sección <c>PlatformAudit</c> de cada servicio productor. Apagada por defecto.</summary>
public sealed class PlatformAuditOptions
{
    public const string SectionName = "PlatformAudit";

    public bool Enabled { get; set; }

    /// <summary>F1-10 (PC-03): exige ticket en las acciones sobre una oficina. Apagada por defecto.</summary>
    public bool RequireTicketForOfficeActions { get; set; }
}

/// <summary>Lo que hizo el operador. <see cref="Before"/> y <see cref="After"/> pasan por <see cref="AuditSnapshotGuard"/>.</summary>
public sealed record PlatformOperatorAction(string Action, string ResourceType, string ResourceId)
{
    public Guid? TargetTenantId { get; init; }
    public string Outcome { get; init; } = PlatformOperatorActionOutcomes.Succeeded;
    public string? Reason { get; init; }
    public string? TicketId { get; init; }
    public object? Before { get; init; }
    public object? After { get; init; }
    public bool IsSensitiveRead { get; init; }

    /// <summary>Traza de la petición o el mensaje que originó la acción.</summary>
    public string CorrelationId { get; init; } = string.Empty;
}

/// <summary>
/// Arma y publica <see cref="PlatformOperatorActionRecordedIntegrationEvent"/>. Solo registra a operadores
/// (<c>PlatformAdmin</c>) y solo con <see cref="PlatformAuditOptions.Enabled"/>; para el resto no hace nada.
/// Vive en Messaging (no en la raíz de BuildingBlocks) para que la capa Application de cada servicio lo use.
/// </summary>
public static class PlatformOperatorAudit
{
    public static readonly Error MissingOperator = new(
        "Platform.AuditOperatorMissing",
        "The operator identity is missing from the request."
    );

    /// <summary>Null cuando no corresponde registrar (apagado o actor de oficina).</summary>
    public static Result<PlatformOperatorActionRecordedIntegrationEvent?> Build(
        PlatformAuditOptions options,
        ClaimsPrincipal user,
        IPAddress? remoteIp,
        string sourceService,
        PlatformOperatorAction action
    )
    {
        if (!options.Enabled || !user.IsPlatformAdmin())
            return Result.Success<PlatformOperatorActionRecordedIntegrationEvent?>(null);
        return user.TryGetUserId(out var operatorId)
            ? BuildFor(options, operatorId, remoteIp, sourceService, action)
            : Result.Failure<PlatformOperatorActionRecordedIntegrationEvent?>(MissingOperator);
    }

    /// <summary>Para handlers detrás de un endpoint que ya exige <c>PlatformAdmin</c>: el llamador pasa el id.</summary>
    public static Result<PlatformOperatorActionRecordedIntegrationEvent?> BuildFor(
        PlatformAuditOptions options,
        Guid operatorUserId,
        IPAddress? remoteIp,
        string sourceService,
        PlatformOperatorAction action
    )
    {
        if (!options.Enabled)
            return Result.Success<PlatformOperatorActionRecordedIntegrationEvent?>(null);
        if (operatorUserId == Guid.Empty)
            return Result.Failure<PlatformOperatorActionRecordedIntegrationEvent?>(MissingOperator);
        var operatorId = operatorUserId;

        string? reason = null;
        if (action.Reason is not null)
        {
            var parsed = PlatformReason.Create(action.Reason);
            if (parsed.IsFailure)
                return Result.Failure<PlatformOperatorActionRecordedIntegrationEvent?>(parsed.Error);
            reason = parsed.Value.Value;
        }

        var before = AuditSnapshotGuard.Serialize(action.Before);
        if (before.IsFailure)
            return Result.Failure<PlatformOperatorActionRecordedIntegrationEvent?>(before.Error);
        var after = AuditSnapshotGuard.Serialize(action.After);
        if (after.IsFailure)
            return Result.Failure<PlatformOperatorActionRecordedIntegrationEvent?>(after.Error);

        return Result.Success<PlatformOperatorActionRecordedIntegrationEvent?>(
            new PlatformOperatorActionRecordedIntegrationEvent
            {
                TenantId = PlatformTenant.Id,
                OperatorUserId = operatorId,
                Action = action.Action,
                ResourceType = action.ResourceType,
                ResourceId = action.ResourceId,
                TargetTenantId = action.TargetTenantId,
                Outcome = action.Outcome,
                Reason = reason,
                TicketId = action.TicketId?.Trim(),
                BeforeJson = before.Value,
                AfterJson = after.Value,
                IsSensitiveRead = action.IsSensitiveRead,
                IpMasked = OperatorIpMask.Mask(remoteIp),
                SourceService = sourceService,
                CorrelationId = action.CorrelationId,
            }
        );
    }

    /// <summary>
    /// Con el sello del comando (V2-F2-L04). La Api solo sella con la auditoría encendida y un PlatformAdmin, así que
    /// sin sello (oficina, apagado o mensaje interno) no corresponde registrar.
    /// </summary>
    public static Result<PlatformOperatorActionRecordedIntegrationEvent?> BuildFor(
        PlatformOperatorStamp? stamp,
        string sourceService,
        PlatformOperatorAction action
    )
    {
        if (stamp is null)
            return Result.Success<PlatformOperatorActionRecordedIntegrationEvent?>(null);
        // F1-10 (PC-03): sobre una oficina, el ticket es obligatorio si el servicio lo exige.
        var ticket = string.IsNullOrWhiteSpace(action.TicketId) ? stamp.TicketId : action.TicketId;
        if (stamp.TicketRequired && ticket is null && PlatformTicket.AppliesTo(action.TargetTenantId, action.Outcome))
            return Result.Failure<PlatformOperatorActionRecordedIntegrationEvent?>(PlatformTicket.Required);
        action = action with { TicketId = ticket };
        return BuildFor(
            new PlatformAuditOptions { Enabled = true },
            stamp.OperatorUserId,
            IPAddress.TryParse(stamp.RemoteIp, out var ip) ? ip : null,
            sourceService,
            string.IsNullOrEmpty(action.CorrelationId) ? action with { CorrelationId = stamp.CorrelationId } : action
        );
    }

    /// <summary>Publica por el bus del handler (outbox): guardar antes de llamar.</summary>
    public static async Task<Result> RecordAsync(
        IMessageBus bus,
        PlatformAuditOptions options,
        ClaimsPrincipal user,
        IPAddress? remoteIp,
        string sourceService,
        PlatformOperatorAction action
    )
    {
        var built = Build(options, user, remoteIp, sourceService, action);
        if (built.IsFailure)
            return Result.Failure(built.Error);
        if (built.Value is { } record)
            await bus.PublishAsync(record);
        return Result.Success();
    }
}
