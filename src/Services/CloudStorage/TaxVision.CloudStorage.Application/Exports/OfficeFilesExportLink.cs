using System.Security.Cryptography;
using System.Text;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using TaxVision.CloudStorage.Application.Abstractions;
using TaxVision.CloudStorage.Domain.Audit;

namespace TaxVision.CloudStorage.Application.Exports;

/// <summary>
/// Lo que el enlace de descarga recuerda del TenantAdmin que lo pidió: su oficina y lo que la exportación recorta por
/// él (asignaciones y módulos legibles). Nunca credenciales.
/// </summary>
public sealed record OfficeFilesExportTicket(
    Guid TenantId,
    Guid ActorId,
    bool BypassAssignmentFilter,
    IReadOnlyList<Guid> AssignedCustomerIds,
    IReadOnlyList<FileReadSurface>? ReadableSurfaces,
    bool HidesOwnerMediated
)
{
    public static OfficeFilesExportTicket From(Guid tenantId, Guid actorId, StorageActorScope scope) =>
        new(
            tenantId,
            actorId,
            scope.BypassAssignmentFilter,
            [.. scope.AssignedCustomerIds],
            scope.ReadableSurfaces is null ? null : [.. scope.ReadableSurfaces],
            scope.HidesOwnerMediated
        );

    public StorageActorScope ToScope() =>
        new(false, null)
        {
            TenantId = TenantId,
            BypassAssignmentFilter = BypassAssignmentFilter,
            AssignedCustomerIds = AssignedCustomerIds,
            ReadableSurfaces = ReadableSurfaces is null ? null : new HashSet<FileReadSurface>(ReadableSurfaces),
            HidesOwnerMediated = HidesOwnerMediated,
        };
}

/// <summary>Enlaces de un solo uso: se guardan por el hash del token y se consumen al leerlos.</summary>
public interface IOfficeFilesExportLinkStore
{
    Task SaveAsync(string tokenHash, OfficeFilesExportTicket ticket, TimeSpan lifetime, CancellationToken ct);

    /// <summary>Devuelve el vale y lo borra en la misma operación; <c>null</c> si no existe, venció o ya se usó.</summary>
    Task<OfficeFilesExportTicket?> RedeemAsync(string tokenHash, CancellationToken ct);
}

/// <summary>Ruta relativa al Gateway (el cliente le antepone su base) y vencimiento.</summary>
public sealed record OfficeFilesExportLink(string Url, DateTime ExpiresAtUtc);

public static class OfficeFilesExportLinks
{
    public const string DownloadPathPrefix = "/storage/exports/office-files/download/";
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(5);
    private const int TokenBytes = 32;

    /// <summary>Token opaco de 256 bits en base64url (43 caracteres).</summary>
    public static string NewToken() =>
        Convert
            .ToBase64String(RandomNumberGenerator.GetBytes(TokenBytes))
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');

    public static string Hash(string token) =>
        Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(token))).ToLowerInvariant();

    /// <summary>Descarta lo que no puede ser un token antes de ir a Redis.</summary>
    public static bool IsWellFormed(string? token) =>
        token is { Length: 43 } && token.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');
}

public sealed record IssueOfficeFilesExportLinkCommand(
    Guid TenantId,
    Guid ActorId,
    StorageActorScope Scope,
    RequestAuditContext Audit
);

/// <summary>
/// Emite el enlace de descarga del ZIP de la oficina y lo audita. El vale se guarda antes de auditar: si la auditoría
/// falla, el enlace nunca sale y vence solo.
/// </summary>
public static class IssueOfficeFilesExportLinkHandler
{
    public const string AuditAction = "export.office_files.link_issued";

    public static async Task<Result<OfficeFilesExportLink>> Handle(
        IssueOfficeFilesExportLinkCommand command,
        IOfficeFilesExportLinkStore links,
        IStorageAuditRepository audit,
        ISystemClock clock,
        IUnitOfWork unitOfWork,
        CancellationToken ct
    )
    {
        var token = OfficeFilesExportLinks.NewToken();
        var now = clock.UtcNow;
        var expiresAtUtc = now.Add(OfficeFilesExportLinks.Lifetime);

        await links.SaveAsync(
            OfficeFilesExportLinks.Hash(token),
            OfficeFilesExportTicket.From(command.TenantId, command.ActorId, command.Scope),
            OfficeFilesExportLinks.Lifetime,
            ct
        );

        audit.Add(
            StorageAccessLog.Create(
                command.TenantId,
                null,
                command.ActorId,
                AuditAction,
                "success",
                command.Audit.IpAddress,
                command.Audit.UserAgent,
                command.Audit.CorrelationId,
                $"expiresAtUtc={expiresAtUtc:O}",
                now
            )
        );
        await unitOfWork.SaveChangesAsync(ct);

        return Result.Success(
            new OfficeFilesExportLink(OfficeFilesExportLinks.DownloadPathPrefix + token, expiresAtUtc)
        );
    }
}
