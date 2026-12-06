using BuildingBlocks.Domain;

namespace TaxVision.Auth.Domain.Platform;

/// <summary>Historial de solo escritura del modo de autorización: versión, antes, después, motivo, quién y cuándo.</summary>
public sealed class PlatformAuthorizationPolicyChange
{
    private PlatformAuthorizationPolicyChange() { }

    public Guid Id { get; private set; }
    public Guid PolicyId { get; private set; }
    public long Version { get; private set; }
    public string Before { get; private set; } = default!;
    public string After { get; private set; } = default!;
    public string Reason { get; private set; } = default!;

    [UserReference(UserReferenceKind.Provenance, Note = "Operador que cambió el modo; auditoría.")]
    public Guid ChangedByUserId { get; private set; }
    public DateTime AtUtc { get; private set; }

    internal static PlatformAuthorizationPolicyChange Record(
        Guid policyId,
        long version,
        string before,
        string after,
        string reason,
        Guid changedByUserId,
        DateTime atUtc
    ) =>
        new()
        {
            Id = Guid.NewGuid(),
            PolicyId = policyId,
            Version = version,
            Before = before,
            After = after,
            Reason = reason,
            ChangedByUserId = changedByUserId,
            AtUtc = atUtc,
        };
}
