using BuildingBlocks.Domain;
using BuildingBlocks.Platform.OperatorAudit;
using BuildingBlocks.Results;
using BuildingBlocks.Tenancy;

namespace TaxVision.Auth.Domain.TenantDomains;

/// <summary>
/// Nombre reservado extra que agrega un operador desde la consola (la lista base vive en el código).
/// Se compara por esqueleto, igual que la lista base.
/// </summary>
public sealed class ReservedSubdomainEntry
{
    private ReservedSubdomainEntry() { }

    public Guid Id { get; private set; }
    public string Slug { get; private set; } = string.Empty;
    public string Skeleton { get; private set; } = string.Empty;
    public string Reason { get; private set; } = string.Empty;

    [UserReference(UserReferenceKind.Provenance, Note = "Operador que agregó el nombre; auditoría.")]
    public Guid CreatedByUserId { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }

    public static Result<ReservedSubdomainEntry> Create(
        string? slug,
        string? reason,
        Guid createdByUserId,
        DateTime nowUtc
    )
    {
        var format = SubdomainSlug.FromAccepted(slug);
        if (format.IsFailure)
            return Result.Failure<ReservedSubdomainEntry>(format.Error);

        var parsedReason = PlatformReason.Create(reason);
        if (parsedReason.IsFailure)
            return Result.Failure<ReservedSubdomainEntry>(parsedReason.Error);

        return Result.Success(
            new ReservedSubdomainEntry
            {
                Id = Guid.NewGuid(),
                Slug = format.Value.Value,
                Skeleton = ReservedSubdomainNames.Skeleton(format.Value.Value),
                Reason = parsedReason.Value.Value,
                CreatedByUserId = createdByUserId,
                CreatedAtUtc = nowUtc,
            }
        );
    }
}
