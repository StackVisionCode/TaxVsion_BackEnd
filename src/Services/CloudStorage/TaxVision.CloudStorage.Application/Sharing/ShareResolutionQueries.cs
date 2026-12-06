using BuildingBlocks.Messaging.CloudStorageIntegrationEvents;
using BuildingBlocks.Persistence;
using Microsoft.Extensions.Options;
using TaxVision.CloudStorage.Application.Abstractions;
using TaxVision.CloudStorage.Application.Configuration;
using TaxVision.CloudStorage.Application.Files;
using TaxVision.CloudStorage.Application.Platform;
using TaxVision.CloudStorage.Domain.Audit;
using TaxVision.CloudStorage.Domain.Files;
using TaxVision.CloudStorage.Domain.Sharing;
using Wolverine;

namespace TaxVision.CloudStorage.Application.Sharing;

public enum ShareAccessOutcome
{
    Redirect,
    PasswordRequired,
    Denied,

    /// <summary>Demasiadas contraseñas fallidas: el enlace no acepta intentos por un rato.</summary>
    PasswordLocked,
}

/// <summary>Nunca distingue "no existe" de "revocado/expirado/agotado/sin permiso" — todo colapsa a Denied (anti-enumeracion).</summary>
public sealed record ShareAccessResult(ShareAccessOutcome Outcome, string? PresignedUrl)
{
    public static ShareAccessResult Denied() => new(ShareAccessOutcome.Denied, null);

    public static ShareAccessResult NeedsPassword() => new(ShareAccessOutcome.PasswordRequired, null);

    public static ShareAccessResult PasswordLocked() => new(ShareAccessOutcome.PasswordLocked, null);

    public static ShareAccessResult Redirect(string url) => new(ShareAccessOutcome.Redirect, url);
}

/// <summary>
/// Fase C3 — endpoint publico (sin autenticacion). Sirve Visibility.Public directo,
/// y Visibility.ExternalRecipients cuando RecipientEmail coincide con uno de los
/// recipients del link (verificacion minima sin requerir cuenta). Cualquier otra
/// visibilidad se resuelve solo por ResolvePrivateShareHandler.
///
/// Fase C4 — cuando el link es de tipo Folder, FileId es obligatorio: identifica
/// cual archivo dentro del arbol se quiere servir (ver FolderShareCoverage).
/// </summary>
public sealed record ResolvePublicShareQuery(
    string Token,
    string? Password,
    string? RecipientEmail,
    Guid? FileId,
    string? Ip,
    string? UserAgent
);

public static class ResolvePublicShareHandler
{
    public static async Task<ShareAccessResult> Handle(
        ResolvePublicShareQuery query,
        IShareLinkRepository shares,
        IFileObjectRepository files,
        IFolderRepository folders,
        IObjectStorage storage,
        IShareLinkPasswordHasher passwordHasher,
        IStorageLimitRepository limits,
        IStoragePlatformSettingsProvider platform,
        IStorageAuditRepository audit,
        IOptions<CloudStorageOptions> options,
        ISystemClock clock,
        IMessageBus bus,
        IUnitOfWork unitOfWork,
        CancellationToken ct
    )
    {
        var now = clock.UtcNow;
        var link = await shares.GetByTokenHashAsync(ShareToken.HashOf(query.Token), ct);
        if (link is null)
        {
            await ShareLinkResolutionSignals.PublishAccessDeniedAsync(bus, null, "public", "TokenNotFound", ct);
            return ShareAccessResult.Denied();
        }
        if (!link.IsUsable(now))
        {
            await DenyAndSignalAsync(
                link,
                "NotUsable",
                now,
                audit,
                bus,
                query.Ip,
                query.UserAgent,
                unitOfWork,
                clock,
                ct
            );
            return ShareAccessResult.Denied();
        }
        if (!IsServedByPublicEndpoint(link, query))
        {
            await DenyAndSignalAsync(
                link,
                "VisibilityNotPublic",
                now,
                audit,
                bus,
                query.Ip,
                query.UserAgent,
                unitOfWork,
                clock,
                ct
            );
            return ShareAccessResult.Denied();
        }
        if (await PublicShareOfficeAccess.IsBlockedAsync(link, limits, ct))
        {
            await DenyAndSignalAsync(
                link,
                "OfficeWithoutAccess",
                now,
                audit,
                bus,
                query.Ip,
                query.UserAgent,
                unitOfWork,
                clock,
                ct
            );
            return ShareAccessResult.Denied();
        }

        var password = await SharePasswordGuard.CheckAsync(
            link,
            query.Password,
            passwordHasher,
            limits,
            platform,
            now,
            ct
        );
        if (password == SharePasswordOutcome.Missing)
            return ShareAccessResult.NeedsPassword();
        if (password is SharePasswordOutcome.Wrong or SharePasswordOutcome.Locked)
        {
            var locked = password == SharePasswordOutcome.Locked;
            AuditDenied(link, null, query.Ip, query.UserAgent, audit, clock);
            await unitOfWork.SaveChangesAsync(ct);
            await ShareLinkResolutionSignals.PublishAccessDeniedAsync(
                bus,
                link,
                "public",
                locked ? "PasswordLocked" : "WrongPassword",
                ct
            );
            return locked ? ShareAccessResult.PasswordLocked() : ShareAccessResult.Denied();
        }

        var file = await ShareLinkResourceResolver.ResolveFileAsync(link, query.FileId, files, folders, ct);
        if (file is null || file.Status != FileStatus.Available)
        {
            AuditDenied(link, null, query.Ip, query.UserAgent, audit, clock);
            await unitOfWork.SaveChangesAsync(ct);
            await ShareLinkResolutionSignals.PublishAccessDeniedAsync(bus, link, "public", "ResourceNotAvailable", ct);
            return ShareAccessResult.Denied();
        }

        var disposition = ShareLinkResolutionSignals.ContentDispositionFor(link.Permission, file.OriginalName);
        var url = await storage.PresignGetAsync(
            options.Value.MainBucket,
            file.ObjectKey,
            TimeSpan.FromMinutes((await platform.GetAsync(ct)).ShareUrlMinutes),
            disposition,
            ct
        );
        link.RegisterAccess(now);
        AuditAccessed(link, file.Id, query.Ip, query.UserAgent, audit, clock);
        await unitOfWork.SaveChangesAsync(ct);
        await ShareLinkResolutionSignals.PublishAccessedAsync(bus, link, file.Id, file.CreatedBy, "public", ct);
        return ShareAccessResult.Redirect(url.ToString());
    }

    private static async Task DenyAndSignalAsync(
        ShareLink link,
        string reason,
        DateTime now,
        IStorageAuditRepository audit,
        IMessageBus bus,
        string? ip,
        string? userAgent,
        IUnitOfWork unitOfWork,
        ISystemClock clock,
        CancellationToken ct
    )
    {
        AuditDenied(link, null, ip, userAgent, audit, clock);
        await unitOfWork.SaveChangesAsync(ct);
        await ShareLinkResolutionSignals.PublishAccessDeniedAsync(bus, link, "public", reason, ct);
        if (reason == "NotUsable" && link.IsExpired(now) && link.Status == ShareStatus.Active)
            await ShareLinkResolutionSignals.PublishExpiredAsync(bus, link, ct);
    }

    private static bool IsServedByPublicEndpoint(ShareLink link, ResolvePublicShareQuery query) =>
        link.Visibility switch
        {
            ShareVisibility.Public => true,
            ShareVisibility.ExternalLink => true,
            ShareVisibility.ExternalRecipients => !string.IsNullOrWhiteSpace(query.RecipientEmail)
                && link.HasEmailRecipient(query.RecipientEmail),
            _ => false,
        };

    private static void AuditAccessed(
        ShareLink link,
        Guid fileId,
        string? ip,
        string? userAgent,
        IStorageAuditRepository audit,
        ISystemClock clock
    ) =>
        audit.Add(
            StorageAccessLog.Create(
                link.TenantId,
                fileId,
                link.CreatedByUserId,
                "share.accessed",
                "success",
                ip,
                userAgent,
                link.Id.ToString(),
                "channel=public",
                clock.UtcNow
            )
        );

    private static void AuditDenied(
        ShareLink link,
        Guid? fileId,
        string? ip,
        string? userAgent,
        IStorageAuditRepository audit,
        ISystemClock clock
    ) =>
        audit.Add(
            StorageAccessLog.Create(
                link.TenantId,
                fileId,
                link.CreatedByUserId,
                "share.access-denied",
                "forbidden",
                ip,
                userAgent,
                link.Id.ToString(),
                "channel=public",
                clock.UtcNow
            )
        );
}

/// <summary>
/// Fase C3 — endpoint privado [Authorize]: el token es necesario pero NO
/// suficiente. Fail-closed: el tenant del JWT debe coincidir con el tenant del
/// link, aunque el token en si sea valido — un actor de otro tenant con el token
/// correcto igual recibe Denied.
///
/// Fase C4 — cuando el link es de tipo Folder, FileId es obligatorio: identifica
/// cual archivo dentro del arbol se quiere servir (ver FolderShareCoverage).
/// </summary>
public sealed record ResolvePrivateShareQuery(
    string Token,
    Guid JwtTenantId,
    Guid JwtUserId,
    StorageActorScope Scope,
    Guid? FileId,
    string? Ip,
    string? UserAgent
);

public static class ResolvePrivateShareHandler
{
    public static async Task<ShareAccessResult> Handle(
        ResolvePrivateShareQuery query,
        IShareLinkRepository shares,
        IFileObjectRepository files,
        IFolderRepository folders,
        IObjectStorage storage,
        IStoragePlatformSettingsProvider platform,
        IStorageAuditRepository audit,
        IOptions<CloudStorageOptions> options,
        ISystemClock clock,
        IMessageBus bus,
        IUnitOfWork unitOfWork,
        CancellationToken ct
    )
    {
        var now = clock.UtcNow;
        var link = await shares.GetByTokenHashAsync(ShareToken.HashOf(query.Token), ct);
        if (link is null)
        {
            await ShareLinkResolutionSignals.PublishAccessDeniedAsync(bus, null, "private", "TokenNotFound", ct);
            return ShareAccessResult.Denied();
        }
        if (!link.IsUsable(now) || link.Visibility is ShareVisibility.Public or ShareVisibility.ExternalLink)
        {
            AuditDenied(link, query, audit, clock);
            await unitOfWork.SaveChangesAsync(ct);
            await ShareLinkResolutionSignals.PublishAccessDeniedAsync(bus, link, "private", "NotUsable", ct);
            if (link.IsExpired(now) && link.Status == ShareStatus.Active)
                await ShareLinkResolutionSignals.PublishExpiredAsync(bus, link, ct);
            return ShareAccessResult.Denied();
        }

        if (query.JwtTenantId != link.TenantId)
        {
            AuditDenied(link, query, audit, clock);
            await unitOfWork.SaveChangesAsync(ct);
            await ShareLinkResolutionSignals.PublishAccessDeniedAsync(bus, link, "private", "TenantMismatch", ct);
            return ShareAccessResult.Denied();
        }

        var authorization = Authorize(link, query);
        if (authorization == ShareAuthorization.Denied)
        {
            AuditDenied(link, query, audit, clock);
            await unitOfWork.SaveChangesAsync(ct);
            await ShareLinkResolutionSignals.PublishAccessDeniedAsync(bus, link, "private", "NotAuthorized", ct);
            return ShareAccessResult.Denied();
        }

        var file = await ShareLinkResourceResolver.ResolveFileAsync(link, query.FileId, files, folders, ct);
        if (file is null || file.Status != FileStatus.Available)
        {
            AuditDenied(link, query, audit, clock);
            await unitOfWork.SaveChangesAsync(ct);
            await ShareLinkResolutionSignals.PublishAccessDeniedAsync(bus, link, "private", "ResourceNotAvailable", ct);
            return ShareAccessResult.Denied();
        }

        // Un link a los clientes del tenant sin destinatarios concretos solo llega al dueño del
        // archivo: el scope del portal se resuelve recién acá, con el archivo en mano.
        if (authorization == ShareAuthorization.RequiresResourceScope && !query.Scope.CanAccess(file))
        {
            AuditDenied(link, query, audit, clock);
            await unitOfWork.SaveChangesAsync(ct);
            await ShareLinkResolutionSignals.PublishAccessDeniedAsync(bus, link, "private", "NotAuthorized", ct);
            return ShareAccessResult.Denied();
        }

        var disposition = ShareLinkResolutionSignals.ContentDispositionFor(link.Permission, file.OriginalName);
        var url = await storage.PresignGetAsync(
            options.Value.MainBucket,
            file.ObjectKey,
            TimeSpan.FromMinutes((await platform.GetAsync(ct)).ShareUrlMinutes),
            disposition,
            ct
        );
        link.RegisterAccess(now);
        audit.Add(
            StorageAccessLog.Create(
                link.TenantId,
                file.Id,
                query.JwtUserId,
                "share.accessed",
                "success",
                query.Ip,
                query.UserAgent,
                link.Id.ToString(),
                "channel=private",
                clock.UtcNow
            )
        );
        await unitOfWork.SaveChangesAsync(ct);
        await ShareLinkResolutionSignals.PublishAccessedAsync(bus, link, file.Id, file.CreatedBy, "private", ct);
        return ShareAccessResult.Redirect(url.ToString());
    }

    private enum ShareAuthorization
    {
        Denied,
        Allowed,

        /// <summary>Falta comprobar que el recurso sea del propio cliente; necesita el archivo resuelto.</summary>
        RequiresResourceScope,
    }

    private static ShareAuthorization Authorize(ShareLink link, ResolvePrivateShareQuery query) =>
        link.Visibility switch
        {
            // "Solo el tenant" es el personal de la oficina. Un cliente del portal es del mismo
            // tenant y entraba acá con cualquier token válido, sin ser destinatario de nada.
            ShareVisibility.TenantOnly => query.Scope.IsCustomerPortal
                ? ShareAuthorization.Denied
                : ShareAuthorization.Allowed,
            ShareVisibility.SpecificUsers => link.HasUserRecipient(query.JwtUserId)
                ? ShareAuthorization.Allowed
                : ShareAuthorization.Denied,
            ShareVisibility.TenantCustomers => AuthorizeCustomer(link, query.Scope),
            _ => ShareAuthorization.Denied,
        };

    private static ShareAuthorization AuthorizeCustomer(ShareLink link, StorageActorScope scope)
    {
        if (scope is not { IsCustomerPortal: true, CustomerId: { } customerId })
            return ShareAuthorization.Denied;
        if (link.HasAnyRecipient)
            return link.HasCustomerRecipient(customerId) ? ShareAuthorization.Allowed : ShareAuthorization.Denied;

        // Sin destinatarios el link no dice a qué cliente va: se cae al scope del recurso.
        return ShareAuthorization.RequiresResourceScope;
    }

    private static void AuditDenied(
        ShareLink link,
        ResolvePrivateShareQuery query,
        IStorageAuditRepository audit,
        ISystemClock clock
    ) =>
        audit.Add(
            StorageAccessLog.Create(
                link.TenantId,
                link.ResourceId,
                query.JwtUserId,
                "share.access-denied",
                "forbidden",
                query.Ip,
                query.UserAgent,
                link.Id.ToString(),
                "channel=private",
                clock.UtcNow
            )
        );
}

/// <summary>
/// Página pública de compartir — descriptor NO sensible de un token público, para
/// pintar la landing con marca (nombre/tamaño/permiso) sin servir el archivo. No
/// valida contraseña: si el link la tiene, devuelve solo requiresPassword y OMITE
/// el nombre del archivo (el check real vive en ResolvePublicShareHandler, al
/// descargar). Mismo colapso anti-enumeración: cualquier fallo → NotFound.
/// </summary>
public sealed record ResolvePublicShareMetaQuery(string Token, string? RecipientEmail, Guid? FileId);

public enum ShareMetaOutcome
{
    Available,
    PasswordRequired,
    NotFound,
}

public sealed record ShareMetaResult(
    ShareMetaOutcome Outcome,
    string? FileName,
    long? SizeBytes,
    string? ContentType,
    string? Permission,
    DateTime? ExpiresAtUtc
)
{
    public static ShareMetaResult NotFound() => new(ShareMetaOutcome.NotFound, null, null, null, null, null);

    public static ShareMetaResult PasswordRequired() =>
        new(ShareMetaOutcome.PasswordRequired, null, null, null, null, null);
}

public static class ResolvePublicShareMetaHandler
{
    public static async Task<ShareMetaResult> Handle(
        ResolvePublicShareMetaQuery query,
        IShareLinkRepository shares,
        IFileObjectRepository files,
        IFolderRepository folders,
        IStorageLimitRepository limits,
        ISystemClock clock,
        CancellationToken ct
    )
    {
        var now = clock.UtcNow;
        var link = await shares.GetByTokenHashAsync(ShareToken.HashOf(query.Token), ct);
        if (link is null || !link.IsUsable(now) || !IsServedByPublicEndpoint(link, query.RecipientEmail))
            return ShareMetaResult.NotFound();
        if (await PublicShareOfficeAccess.IsBlockedAsync(link, limits, ct))
            return ShareMetaResult.NotFound();

        if (link.PasswordHash is not null)
            return ShareMetaResult.PasswordRequired();

        var file = await ShareLinkResourceResolver.ResolveFileAsync(link, query.FileId, files, folders, ct);
        if (file is null || file.Status != FileStatus.Available)
            return ShareMetaResult.NotFound();

        return new ShareMetaResult(
            ShareMetaOutcome.Available,
            file.OriginalName,
            file.SizeBytes,
            file.DetectedContentType ?? file.DeclaredContentType,
            link.Permission.ToString(),
            link.ExpiresAtUtc
        );
    }

    private static bool IsServedByPublicEndpoint(ShareLink link, string? recipientEmail) =>
        link.Visibility switch
        {
            ShareVisibility.Public => true,
            ShareVisibility.ExternalLink => true,
            ShareVisibility.ExternalRecipients => !string.IsNullOrWhiteSpace(recipientEmail)
                && link.HasEmailRecipient(recipientEmail),
            _ => false,
        };
}

/// <summary>
/// V2-F5-L14: la oficina del enlace no tiene acceso (suscripción vencida, cancelada o retenida). Sus enlaces
/// públicos no sirven nada mientras dure, con la misma respuesta uniforme; no se revocan ni se borran.
/// </summary>
internal static class PublicShareOfficeAccess
{
    public static async Task<bool> IsBlockedAsync(
        ShareLink link,
        IStorageLimitRepository limits,
        CancellationToken ct
    ) => await limits.GetAsync(link.TenantId, ct) is { IsSuspended: true };
}

/// <summary>
/// Fase C4 — resuelve QUE file servir para un link ya autorizado: si el link es
/// de File, es el propio ResourceId; si es de Folder, el llamador debe indicar
/// cual FileId dentro del arbol quiere, validado por FolderShareCoverage.
/// Compartido por el resolver publico y el privado — misma regla en ambos.
/// </summary>
internal static class ShareLinkResourceResolver
{
    public static async Task<FileObject?> ResolveFileAsync(
        ShareLink link,
        Guid? requestedFileId,
        IFileObjectRepository files,
        IFolderRepository folders,
        CancellationToken ct
    )
    {
        if (link.ResourceType == ShareResourceType.File)
            return Served(await files.GetAsync(link.TenantId, link.ResourceId, ct));

        if (requestedFileId is not { } fileId)
            return null;

        var file = await files.GetAsync(link.TenantId, fileId, ct);
        if (file is null || !await FolderShareCoverage.CoversAsync(link, file, folders, ct))
            return null;

        return Served(file);
    }

    // Un enlace nunca entrega lo que solo media su dueño (chat, grabaciones, notas de voz).
    private static FileObject? Served(FileObject? file) =>
        file is not null && FileReadGate.IsOwnerMediated(file) ? null : file;
}

/// <summary>
/// Fase C4 (completitud) — helpers compartidos por ResolvePublicShareHandler y
/// ResolvePrivateShareHandler para (1) mapear SharePermission a un
/// Content-Disposition real, y (2) publicar los eventos de integracion de
/// acceso/denegacion/expiracion (§31 del plan) sin duplicar la logica entre los
/// dos handlers. Ninguno de estos eventos cambia la respuesta HTTP al cliente —
/// esta siempre sigue siendo el mismo 404/302 generico (anti-enumeracion); son
/// solo para que un consumidor externo (analytics/SIEM) pueda reaccionar.
/// </summary>
internal static class ShareLinkResolutionSignals
{
    /// <summary>
    /// View/Preview -> inline (se renderiza en el browser, no fuerza descarga).
    /// Download -> attachment (fuerza el dialogo de "guardar como").
    /// Upload/EditMetadata no tienen un GET que servir por diseño (son verbos de
    /// escritura, no de lectura) — si de algun modo llegan hasta aca, inline es
    /// el fallback mas seguro (no fuerza una descarga no solicitada).
    /// </summary>
    public static string ContentDispositionFor(SharePermission permission, string originalName)
    {
        var kind = permission == SharePermission.Download ? "attachment" : "inline";
        return ContentDispositionBuilder.Build(kind, originalName);
    }

    public static ValueTask PublishAccessedAsync(
        IMessageBus bus,
        ShareLink link,
        Guid fileId,
        Guid fileCreatedBy,
        string channel,
        CancellationToken ct
    ) =>
        bus.PublishAsync(
            new ShareLinkAccessedIntegrationEvent
            {
                TenantId = link.TenantId,
                ShareLinkId = link.Id,
                FileId = fileId,
                Channel = channel,
                CreatedByUserId = fileCreatedBy,
                CorrelationId = link.Id.ToString(),
            }
        );

    /// <summary>
    /// link puede ser null (token que no resuelve a ningun ShareLink) — en ese
    /// caso no hay TenantId real; se usa Guid.Empty solo para el campo heredado
    /// de IntegrationEvent, ningun consumidor deberia filtrar por el en ese caso
    /// (Reason="TokenNotFound" es la senal a mirar).
    /// </summary>
    public static ValueTask PublishAccessDeniedAsync(
        IMessageBus bus,
        ShareLink? link,
        string channel,
        string reason,
        CancellationToken ct
    ) =>
        bus.PublishAsync(
            new ShareLinkAccessDeniedIntegrationEvent
            {
                TenantId = link?.TenantId ?? Guid.Empty,
                ShareLinkId = link?.Id,
                Channel = channel,
                Reason = reason,
                CorrelationId = link?.Id.ToString() ?? string.Empty,
            }
        );

    public static ValueTask PublishExpiredAsync(IMessageBus bus, ShareLink link, CancellationToken ct) =>
        bus.PublishAsync(
            new ShareLinkExpiredIntegrationEvent
            {
                TenantId = link.TenantId,
                ShareLinkId = link.Id,
                ResourceId = link.ResourceId,
                ExpiresAtUtc = link.ExpiresAtUtc,
                CreatedByUserId = link.CreatedByUserId,
                CorrelationId = link.Id.ToString(),
            }
        );
}
