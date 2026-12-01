using BuildingBlocks.Domain;
using BuildingBlocks.Results;
using TaxVision.Scribe.Domain.ValueObjects;

namespace TaxVision.Scribe.Domain.Templates;

/// <summary>
/// Plantilla de correo (System o Tenant). Raíz de agregado: contiene todas sus
/// <see cref="EmailTemplateVersion"/> y es dueña del invariante "solo una version Published a la vez"
/// (<see cref="PublishVersion"/> supersede automáticamente la Published anterior).
/// </summary>
public sealed class EmailTemplate : BaseEntity, INullableTenantOwned
{
    private readonly List<EmailTemplateVersion> _versions = [];

    private EmailTemplate() { }

    public Guid? TenantId { get; private set; }
    public TemplateScope Scope { get; private set; }
    public TemplateChannel Channel { get; private set; }
    public TemplateKey TemplateKey { get; private set; } = default!;
    public string Name { get; private set; } = default!;
    public string? Description { get; private set; }
    public EmailContentStatus Status { get; private set; }

    [UserReference(UserReferenceKind.Provenance)]
    public Guid CreatedByUserId { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime? UpdatedAtUtc { get; private set; }

    /// <summary>SCR-03: cubre también las versiones, porque todo cambio en ellas pasa por la raíz.</summary>
    public byte[] RowVersion { get; private set; } = [];

    /// <summary>
    /// Carril de envio fijado a mano por un PlatformAdmin. null = lo decide el layout, que es lo normal.
    /// Existe para los casos que el layout no puede saber, no para cambiarlo por gusto.
    /// </summary>
    public string? DispatchScopeOverride { get; private set; }

    [UserReference(UserReferenceKind.Provenance)]
    public Guid? DispatchScopeOverrideByUserId { get; private set; }
    public DateTime? DispatchScopeOverrideAtUtc { get; private set; }

    public IReadOnlyList<EmailTemplateVersion> Versions => _versions.AsReadOnly();

    public static Result<EmailTemplate> CreateNew(
        TemplateScope scope,
        Guid? tenantId,
        TemplateKey templateKey,
        string name,
        string? description,
        Guid createdByUserId,
        DateTime createdAtUtc,
        TemplateChannel channel = TemplateChannel.Email
    )
    {
        if (scope == TemplateScope.Tenant && tenantId is null)
            return Result.Failure<EmailTemplate>(
                new Error("EmailTemplate.TenantRequired", "TenantId is required for Tenant-scoped templates.")
            );

        if (scope == TemplateScope.System && tenantId is not null)
            return Result.Failure<EmailTemplate>(
                new Error("EmailTemplate.TenantNotAllowed", "TenantId must be null for System-scoped templates.")
            );

        if (string.IsNullOrWhiteSpace(name) || name.Length > 200)
            return Result.Failure<EmailTemplate>(
                new Error("EmailTemplate.Name", "Name is required and must be at most 200 characters.")
            );

        return Result.Success(
            new EmailTemplate
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                Scope = scope,
                Channel = channel,
                TemplateKey = templateKey,
                Name = name.Trim(),
                Description = string.IsNullOrWhiteSpace(description) ? null : description.Trim(),
                Status = EmailContentStatus.Active,
                CreatedByUserId = createdByUserId,
                CreatedAtUtc = createdAtUtc,
            }
        );
    }

    public Result<EmailTemplateVersion> AddDraftVersion(
        string subject,
        string htmlStorageKey,
        Guid htmlFileId,
        string? textStorageKey,
        Guid? textFileId,
        string? designJsonStorageKey,
        Guid? designJsonFileId,
        string? previewImageStorageKey,
        Guid? previewImageFileId,
        Guid layoutId,
        int layoutVersionNumber,
        IReadOnlyList<(
            string Name,
            VariableType Type,
            bool Required,
            string? DefaultValue,
            string? Description
        )> variableDefinitions,
        DateTime nowUtc,
        int? seedContentVersion = null,
        string? seedContentHash = null
    )
    {
        if (Channel != TemplateChannel.Email)
            return Result.Failure<EmailTemplateVersion>(
                new Error("EmailTemplate.Channel", "Push templates require a text-only version.")
            );

        return AddVersion(
            subject,
            htmlStorageKey,
            htmlFileId,
            textStorageKey,
            textFileId,
            designJsonStorageKey,
            designJsonFileId,
            previewImageStorageKey,
            previewImageFileId,
            layoutId,
            layoutVersionNumber,
            variableDefinitions,
            nowUtc,
            seedContentVersion,
            seedContentHash
        );
    }

    public Result<EmailTemplateVersion> AddPushDraftVersion(
        string subject,
        string textStorageKey,
        Guid textFileId,
        IReadOnlyList<(
            string Name,
            VariableType Type,
            bool Required,
            string? DefaultValue,
            string? Description
        )> variableDefinitions,
        DateTime nowUtc,
        int? seedContentVersion = null,
        string? seedContentHash = null
    )
    {
        if (Channel != TemplateChannel.Push)
            return Result.Failure<EmailTemplateVersion>(
                new Error("EmailTemplate.Channel", "Email templates require HTML and a layout.")
            );

        if (string.IsNullOrWhiteSpace(textStorageKey) || textFileId == Guid.Empty)
            return Result.Failure<EmailTemplateVersion>(
                new Error("EmailTemplateVersion.TextRequired", "Push templates require text content.")
            );

        return AddVersion(
            subject,
            null,
            null,
            textStorageKey,
            textFileId,
            null,
            null,
            null,
            null,
            null,
            null,
            variableDefinitions,
            nowUtc,
            seedContentVersion,
            seedContentHash
        );
    }

    /// <summary>
    /// SCR-PD (INV-8): restaurar nunca reactiva una versión. Crea un borrador nuevo, con el número siguiente, que
    /// apunta al mismo contenido de una versión ARCHIVADA (no sube archivos). La publicada no cambia hasta publicar.
    /// </summary>
    public Result<EmailTemplateVersion> StartDraftFrom(Guid versionId, DateTime nowUtc)
    {
        EmailTemplateVersion? source = null;
        foreach (var version in _versions)
            if (version.Id == versionId)
                source = version;
        if (source is null)
            return Result.Failure<EmailTemplateVersion>(
                new Error("EmailTemplate.VersionNotFound", $"Version {versionId} was not found on this template.")
            );
        if (source.Status != EmailVersionStatus.Archived)
            return Result.Failure<EmailTemplateVersion>(
                new Error("EmailTemplateVersion.NotArchived", "Only an archived version can be restored.")
            );

        var variables = new List<(string, VariableType, bool, string?, string?)>();
        foreach (var definition in source.VariableDefinitions)
            variables.Add(
                (definition.Name, definition.Type, definition.Required, definition.DefaultValue, definition.Description)
            );
        return AddVersion(
            source.Subject,
            source.HtmlStorageKey,
            source.HtmlFileId,
            source.TextStorageKey,
            source.TextFileId,
            source.DesignJsonStorageKey,
            source.DesignJsonFileId,
            source.PreviewImageStorageKey,
            source.PreviewImageFileId,
            source.LayoutId,
            source.LayoutVersionNumber,
            variables,
            nowUtc,
            seedContentVersion: null,
            seedContentHash: null
        );
    }

    private Result<EmailTemplateVersion> AddVersion(
        string subject,
        string? htmlStorageKey,
        Guid? htmlFileId,
        string? textStorageKey,
        Guid? textFileId,
        string? designJsonStorageKey,
        Guid? designJsonFileId,
        string? previewImageStorageKey,
        Guid? previewImageFileId,
        Guid? layoutId,
        int? layoutVersionNumber,
        IReadOnlyList<(
            string Name,
            VariableType Type,
            bool Required,
            string? DefaultValue,
            string? Description
        )> variableDefinitions,
        DateTime nowUtc,
        int? seedContentVersion,
        string? seedContentHash
    )
    {
        if (Status != EmailContentStatus.Active)
            return Result.Failure<EmailTemplateVersion>(
                new Error("EmailTemplate.NotActive", "Cannot add a version to a non-active template.")
            );

        var nextVersionNumber = 1;
        foreach (var version in _versions)
            if (version.VersionNumber >= nextVersionNumber)
                nextVersionNumber = version.VersionNumber + 1;

        var versionResult = EmailTemplateVersion.CreateDraft(
            Id,
            nextVersionNumber,
            subject,
            htmlStorageKey,
            htmlFileId,
            textStorageKey,
            textFileId,
            designJsonStorageKey,
            designJsonFileId,
            previewImageStorageKey,
            previewImageFileId,
            layoutId,
            layoutVersionNumber,
            Channel,
            variableDefinitions,
            nowUtc,
            seedContentVersion,
            seedContentHash
        );
        if (versionResult.IsFailure)
            return versionResult;

        _versions.Add(versionResult.Value);
        UpdatedAtUtc = nowUtc;
        return versionResult;
    }

    /// <summary>Publica una versión Draft y archiva automáticamente la que estaba Published (invariante: solo una a la vez).</summary>
    public Result PublishVersion(Guid versionId, Guid publishedByUserId, DateTime publishedAtUtc)
    {
        var version = _versions.Find(v => v.Id == versionId);
        if (version is null)
            return Result.Failure(
                new Error("EmailTemplate.VersionNotFound", $"Version {versionId} was not found on this template.")
            );

        var publishResult = version.Publish(publishedByUserId, publishedAtUtc);
        if (publishResult.IsFailure)
            return publishResult;

        foreach (var other in _versions)
            if (other.Id != versionId && other.Status == EmailVersionStatus.Published)
                other.Archive();

        UpdatedAtUtc = publishedAtUtc;
        return Result.Success();
    }

    /// <summary>
    /// Purga (elimina definitivamente) las versiones Archived creadas antes de
    /// <paramref name="cutoffUtc"/> — Fase 10, retention job. Nunca toca la versión Published ni
    /// ninguna Draft, sin importar su edad — solo Archived es candidata. Los blobs de CloudStorage
    /// que esas versiones referenciaban NO se borran acá: Scribe solo tiene subida/lectura
    /// (<c>ITemplateStorageService</c>), no delete; la limpieza de blobs huérfanos es
    /// responsabilidad del recycle bin de CloudStorage, no de Scribe.
    /// </summary>
    public IReadOnlyList<Guid> PurgeArchivedVersionsOlderThan(DateTime cutoffUtc, DateTime nowUtc)
    {
        var purgedIds = new List<Guid>();
        for (var i = _versions.Count - 1; i >= 0; i--)
        {
            var version = _versions[i];
            if (version.Status == EmailVersionStatus.Archived && version.CreatedAtUtc < cutoffUtc)
            {
                purgedIds.Add(version.Id);
                _versions.RemoveAt(i);
            }
        }

        if (purgedIds.Count > 0)
            UpdatedAtUtc = nowUtc;
        return purgedIds;
    }

    /// <summary>
    /// CloudStorage rechazó <paramref name="fileId"/> (nunca va a existir): las Draft sueltan las
    /// referencias opcionales que lo apuntan. Idempotente; devuelve si cambió algo.
    /// </summary>
    public bool ReleaseRejectedFile(Guid fileId, DateTime nowUtc)
    {
        var released = false;
        foreach (var version in _versions)
            released |= version.ReleaseRejectedOptionalFile(fileId, Channel);

        if (released)
            UpdatedAtUtc = nowUtc;
        return released;
    }

    /// <summary>Drafts cuyo contenido obligatorio es <paramref name="fileId"/>: no se pueden publicar, hay que guardar otra.</summary>
    public IReadOnlyList<int> DraftsBlockedByRejectedFile(Guid fileId) =>
        _versions
            .Where(v => v.Status == EmailVersionStatus.Draft && v.RequiresFile(fileId, Channel))
            .Select(v => v.VersionNumber)
            .ToList();

    /// <summary>
    /// Fija el carril a mano, o lo suelta con <paramref name="scope"/> null para volver al layout.
    ///
    /// <para>La validacion contra el layout NO vive aca: el agregado no conoce el EmailLayout de su
    /// version publicada. La hace el handler, que si puede leerlo — ver
    /// <c>SetTemplateDispatchScopeHandler</c>.</para>
    /// </summary>
    public Result OverrideDispatchScope(string? scope, Guid actorUserId, DateTime nowUtc)
    {
        if (Status == EmailContentStatus.Deleted)
            return Result.Failure(new Error("EmailTemplate.Deleted", "A deleted template cannot change its lane."));

        if (scope is not null && scope is not ("System" or "TenantPreferred"))
            return Result.Failure(
                new Error("EmailTemplate.UnknownDispatchScope", "The lane must be System or TenantPreferred.")
            );

        DispatchScopeOverride = scope;
        DispatchScopeOverrideByUserId = scope is null ? null : actorUserId;
        DispatchScopeOverrideAtUtc = scope is null ? null : nowUtc;
        UpdatedAtUtc = nowUtc;
        return Result.Success();
    }

    public Result DeprecateTemplate(DateTime updatedAtUtc)
    {
        if (Status == EmailContentStatus.Deleted)
            return Result.Failure(new Error("EmailTemplate.Deleted", "A deleted template cannot be deprecated."));

        if (Status == EmailContentStatus.Deprecated)
            return Result.Failure(new Error("EmailTemplate.AlreadyDeprecated", "Template is already deprecated."));

        Status = EmailContentStatus.Deprecated;
        UpdatedAtUtc = updatedAtUtc;
        return Result.Success();
    }
}
