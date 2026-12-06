using BuildingBlocks.Domain;
using BuildingBlocks.Platform.OperatorAudit;
using BuildingBlocks.Results;
using BuildingBlocks.Tenancy;

namespace TaxVision.Auth.Domain.Platform;

/// <summary>
/// Firma de un operador sobre una versión publicada del aviso (DV2-22): nombre escrito, ubicación declarada e IP
/// enmascarada. Una por operador y versión. Solo la ubicación se corrige, por otra persona y con motivo.
/// </summary>
public sealed class OperatorAttestation : TenantEntity
{
    public const int MinNameLength = 2;
    public const int MaxNameLength = 200;

    private OperatorAttestation() { }

    [UserReference(UserReferenceKind.Provenance, Note = "PlatformAdmin que firmó el aviso.")]
    public Guid UserId { get; private set; }
    public Guid NoticeVersionId { get; private set; }
    public int NoticeVersion { get; private set; }
    public string ContentHash { get; private set; } = default!;
    public string TypedFullName { get; private set; } = default!;
    public bool LocatedInUnitedStates { get; private set; }
    public string? IpMasked { get; private set; }
    public DateTime SignedAtUtc { get; private set; }

    [UserReference(UserReferenceKind.Provenance, Note = "PlatformAdmin que corrigió la ubicación; auditoría.")]
    public Guid? LocationCorrectedByUserId { get; private set; }
    public string? LocationCorrectionReason { get; private set; }
    public DateTime? LocationCorrectedAtUtc { get; private set; }

    public static Result<OperatorAttestation> Sign(
        Guid userId,
        OperatorNoticeVersion current,
        Guid versionId,
        string? typedFullName,
        bool? locatedInUnitedStates,
        string? ipMasked,
        DateTime now
    )
    {
        if (current.Status != OperatorNoticeStatus.Published || current.Id != versionId || current.Version is null)
            return Result.Failure<OperatorAttestation>(AttestationErrors.VersionNotCurrent);
        var name = typedFullName?.Trim() ?? string.Empty;
        if (name.Length is < MinNameLength or > MaxNameLength)
            return Result.Failure<OperatorAttestation>(AttestationErrors.TypedNameInvalid);
        if (locatedInUnitedStates is null)
            return Result.Failure<OperatorAttestation>(AttestationErrors.LocationRequired);

        var attestation = new OperatorAttestation
        {
            UserId = userId,
            NoticeVersionId = current.Id,
            NoticeVersion = current.Version.Value,
            ContentHash = current.ContentHash,
            TypedFullName = name,
            LocatedInUnitedStates = locatedInUnitedStates.Value,
            IpMasked = ipMasked,
            SignedAtUtc = now,
        };
        attestation.SetTenant(PlatformTenant.Id);
        return Result.Success(attestation);
    }

    public Result CorrectLocation(bool? locatedInUnitedStates, string? reason, Guid correctorUserId, DateTime now)
    {
        if (correctorUserId == UserId)
            return Result.Failure(AttestationErrors.SelfCorrection);
        var parsed = PlatformReason.Create(reason);
        if (parsed.IsFailure)
            return Result.Failure(parsed.Error);
        if (locatedInUnitedStates is null)
            return Result.Failure(AttestationErrors.LocationRequired);

        LocatedInUnitedStates = locatedInUnitedStates.Value;
        LocationCorrectedByUserId = correctorUserId;
        LocationCorrectionReason = parsed.Value.Value;
        LocationCorrectedAtUtc = now;
        return Result.Success();
    }
}
