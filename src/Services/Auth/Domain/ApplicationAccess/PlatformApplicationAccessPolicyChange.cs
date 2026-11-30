using BuildingBlocks.Domain;

namespace TaxVision.Auth.Domain.ApplicationAccess;

/// <summary>Un cambio del interruptor (auditoría): qué valor, antes y después, por qué, quién y cuándo.</summary>
public sealed class PlatformApplicationAccessPolicyChange
{
    private PlatformApplicationAccessPolicyChange() { }

    public Guid Id { get; private set; }
    public Guid PolicyId { get; private set; }
    public string Setting { get; private set; } = default!;
    public string Before { get; private set; } = default!;
    public string After { get; private set; } = default!;
    public string Reason { get; private set; } = default!;

    [UserReference(UserReferenceKind.Provenance, Note = "PlatformAdmin que hizo el cambio; auditoría.")]
    public Guid ChangedBy { get; private set; }
    public DateTime AtUtc { get; private set; }

    internal static PlatformApplicationAccessPolicyChange Record(
        Guid policyId,
        string setting,
        string before,
        string after,
        string reason,
        Guid changedBy,
        DateTime atUtc
    ) =>
        new()
        {
            Id = Guid.NewGuid(),
            PolicyId = policyId,
            Setting = setting,
            Before = before,
            After = after,
            Reason = reason,
            ChangedBy = changedBy,
            AtUtc = atUtc,
        };
}
