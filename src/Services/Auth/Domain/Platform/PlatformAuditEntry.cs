using BuildingBlocks.Domain;
using BuildingBlocks.Results;
using BuildingBlocks.Tenancy;

namespace TaxVision.Auth.Domain.Platform;

/// <summary>
/// Acción de un operador de plataforma, guardada una sola vez por evento. Pertenece a la oficina de plataforma
/// (filtro de tenant fail-closed); la oficina afectada va aparte en <see cref="TargetTenantId"/>. Solo se agrega:
/// la base rechaza cambios y borrados de menos de 6 años.
/// </summary>
public sealed class PlatformAuditEntry : TenantEntity
{
    public const int ActionMaxLength = 100;
    public const int ResourceTypeMaxLength = 64;
    public const int ResourceIdMaxLength = 128;
    public const int OutcomeMaxLength = 16;
    public const int ReasonMaxLength = 500;
    public const int TicketIdMaxLength = 64;
    public const int IpMaskedMaxLength = 64;
    public const int SourceServiceMaxLength = 64;
    public const int CorrelationIdMaxLength = 128;

    public static readonly Error Invalid = new(
        "Platform.AuditEntryInvalid",
        "The operator action record is incomplete."
    );

    private static readonly string[] Outcomes = ["Succeeded", "Denied"];

    private PlatformAuditEntry() { }

    public Guid EventId { get; private set; }

    [UserReference(UserReferenceKind.Provenance)]
    public Guid OperatorUserId { get; private set; }
    public string Action { get; private set; } = default!;
    public string ResourceType { get; private set; } = default!;
    public string ResourceId { get; private set; } = default!;
    public Guid? TargetTenantId { get; private set; }
    public string Outcome { get; private set; } = default!;
    public string? Reason { get; private set; }
    public string? TicketId { get; private set; }
    public string? BeforeJson { get; private set; }
    public string? AfterJson { get; private set; }
    public bool IsSensitiveRead { get; private set; }
    public string? IpMasked { get; private set; }
    public string SourceService { get; private set; } = default!;
    public string? CorrelationId { get; private set; }
    public DateTime OccurredAtUtc { get; private set; }
    public DateTime RecordedAtUtc { get; private set; }

    public static Result<PlatformAuditEntry> Record(
        Guid eventId,
        Guid operatorUserId,
        string action,
        string resourceType,
        string resourceId,
        Guid? targetTenantId,
        string outcome,
        string? reason,
        string? ticketId,
        string? beforeJson,
        string? afterJson,
        bool isSensitiveRead,
        string? ipMasked,
        string sourceService,
        string? correlationId,
        DateTime occurredAtUtc,
        DateTime recordedAtUtc
    )
    {
        if (
            eventId == Guid.Empty
            || operatorUserId == Guid.Empty
            || !Fits(action, ActionMaxLength)
            || !Fits(resourceType, ResourceTypeMaxLength)
            || !Fits(resourceId, ResourceIdMaxLength)
            || !Fits(sourceService, SourceServiceMaxLength)
            || !Outcomes.Contains(outcome)
            || reason?.Length > ReasonMaxLength
            || ticketId?.Length > TicketIdMaxLength
            || ipMasked?.Length > IpMaskedMaxLength
        )
            return Result.Failure<PlatformAuditEntry>(Invalid);

        var entry = new PlatformAuditEntry
        {
            EventId = eventId,
            OperatorUserId = operatorUserId,
            Action = action,
            ResourceType = resourceType,
            ResourceId = resourceId,
            TargetTenantId = targetTenantId,
            Outcome = outcome,
            Reason = reason,
            TicketId = ticketId,
            BeforeJson = beforeJson,
            AfterJson = afterJson,
            IsSensitiveRead = isSensitiveRead,
            IpMasked = ipMasked,
            SourceService = sourceService,
            CorrelationId = correlationId is { Length: > CorrelationIdMaxLength }
                ? correlationId[..CorrelationIdMaxLength]
                : correlationId,
            OccurredAtUtc = occurredAtUtc,
            RecordedAtUtc = recordedAtUtc,
        };
        entry.SetTenant(PlatformTenant.Id);
        return Result.Success(entry);
    }

    private static bool Fits(string? value, int maxLength) =>
        !string.IsNullOrWhiteSpace(value) && value.Length <= maxLength;
}
