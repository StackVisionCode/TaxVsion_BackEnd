using BuildingBlocks.Domain;

namespace TaxVision.Campaigns.Domain.FreeChannels;

/// <summary>Un cambio de la política (auditoría): qué valor, antes y después, por qué, quién y cuándo.</summary>
public sealed class FreeChannelPolicyChange
{
    private FreeChannelPolicyChange() { }

    public Guid Id { get; private set; }
    public Guid PolicyId { get; private set; }
    public string Setting { get; private set; } = default!;
    public string Before { get; private set; } = default!;
    public string After { get; private set; } = default!;
    public string Reason { get; private set; } = default!;

    [UserReference(UserReferenceKind.Provenance, Note = "PlatformAdmin que hizo el cambio; auditoría.")]
    public Guid ChangedBy { get; private set; }
    public DateTime AtUtc { get; private set; }

    internal static FreeChannelPolicyChange Record(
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
