using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TaxVision.CloudStorage.Domain.Audit;
using TaxVision.CloudStorage.Domain.Files;
using TaxVision.CloudStorage.Domain.Folders;
using TaxVision.CloudStorage.Domain.Legal;
using TaxVision.CloudStorage.Domain.Providers;
using TaxVision.CloudStorage.Domain.Quotas;
using TaxVision.CloudStorage.Domain.Sharing;

namespace TaxVision.CloudStorage.Infrastructure.Persistence.Configurations;

public sealed class FileObjectConfiguration : IEntityTypeConfiguration<FileObject>
{
    public void Configure(EntityTypeBuilder<FileObject> builder)
    {
        builder.Ignore(file => file.DomainEvents);
        builder.ToTable("Files");
        builder.HasKey(file => file.Id);
        builder.Property(file => file.TenantId).IsRequired();
        builder.Property(file => file.OwnerType).HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(file => file.FolderType).HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(file => file.ObjectKey).HasMaxLength(1024).IsRequired();
        builder.Property(file => file.OriginalName).HasMaxLength(255).IsRequired();
        builder.Property(file => file.DeclaredContentType).HasMaxLength(128).IsRequired();
        builder.Property(file => file.DetectedContentType).HasMaxLength(128);
        builder.Property(file => file.ChecksumSha256).HasMaxLength(64);
        builder.Property(file => file.Status).HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(file => file.StatusBeforeSoftDelete).HasConversion<string>().HasMaxLength(32);
        builder.Property(file => file.LegalHoldOrigin).HasConversion<string>().HasMaxLength(16);
        builder.Property(file => file.UnderlyingHoldOrigin).HasConversion<string>().HasMaxLength(16);
        builder.Property(file => file.ScanReport).HasMaxLength(2048);
        builder.Property(file => file.MultipartUploadId).HasMaxLength(1024);
        builder.Property(file => file.RowVersion).IsRowVersion();
        builder.HasIndex(file => new { file.TenantId, file.Id });
        builder.HasIndex(file => new { file.TenantId, file.ObjectKey }).IsUnique();
        // El INCLUDE cubre la rama Documents del resumen (pendientes de revisión) sin lookups.
        builder
            .HasIndex(file => new
            {
                file.TenantId,
                file.Status,
                file.CreatedAtUtc,
            })
            .IncludeProperties(file => new
            {
                file.OwnerType,
                file.OwnerId,
                file.FolderType,
                file.SourceResourceType,
            });
        // Fase C1 — el job de purga de la papelera escanea cross-tenant por vencimiento;
        // la papelera por tenant ya usa el indice {TenantId, Status, CreatedAtUtc} de arriba.
        builder.HasIndex(file => new { file.Status, file.SoftDeleteExpiresAtUtc });
        // Fase C2 — listar el contenido de una carpeta.
        builder.HasIndex(file => new { file.TenantId, file.FolderId });
        // Resumen del widget Documents: rango por fecha con las columnas del predicado, en cualquier estado. OriginalName
        // cubre los últimos: sin él el plan prefiere recorrer la tabla entera.
        builder
            .HasIndex(file => new { file.TenantId, file.CreatedAtUtc })
            .IsDescending(false, true)
            .IncludeProperties(file => new
            {
                file.Status,
                file.OwnerType,
                file.OwnerId,
                file.FolderType,
                file.SourceResourceType,
                file.OriginalName,
            })
            .HasDatabaseName("IX_Files_Tenant_Created");
        ConfigureCategory(builder);
        ConfigureSource(builder);
    }

    /// <summary>Columna calculada no persistida: los valores viven solo en el índice del desglose de uso.</summary>
    public const string CategoryColumn = "Category";

    private static void ConfigureCategory(EntityTypeBuilder<FileObject> builder)
    {
        builder
            .Property<string>(CategoryColumn)
            .HasMaxLength(StorageCategories.MaxLength)
            .HasComputedColumnSql(StorageCategories.ComputedColumnSql, stored: false);
        builder
            .HasIndex(nameof(FileObject.TenantId), nameof(FileObject.Status), CategoryColumn)
            .IncludeProperties(nameof(FileObject.SizeBytes), nameof(FileObject.StatusBeforeSoftDelete))
            .HasDatabaseName("IX_Files_Tenant_Status_Category");
    }

    // Origen declarado por el servicio dueño e índices de la biblioteca (solo archivos disponibles).
    private static void ConfigureSource(EntityTypeBuilder<FileObject> builder)
    {
        const string available = "[Status] = N'Available'";
        builder.Property(file => file.SourceService).HasMaxLength(FileSourceDeclaration.ServiceMaxLength);
        builder.Property(file => file.SourceResourceType).HasMaxLength(FileSourceDeclaration.ResourceTypeMaxLength);
        builder.Property(file => file.SourceRole).HasMaxLength(FileSourceDeclaration.RoleMaxLength);

        builder
            .HasIndex(file => new
            {
                file.TenantId,
                file.CreatedAtUtc,
                file.Id,
            })
            .IsDescending(false, true, true)
            .IncludeProperties(file => new
            {
                file.OriginalName,
                file.OwnerType,
                file.OwnerId,
                file.FolderType,
                file.SourceResourceType,
                file.SourceRole,
                file.RelatedCustomerId,
                file.CreatedBy,
                file.TaxYear,
                file.SizeBytes,
                file.DetectedContentType,
                file.DeclaredContentType,
            })
            .HasFilter(available)
            .HasDatabaseName("IX_Files_Library_Recent");

        builder
            .HasIndex(file => new
            {
                file.TenantId,
                file.RelatedCustomerId,
                file.CreatedAtUtc,
                file.Id,
            })
            .IsDescending(false, false, true, true)
            .IncludeProperties(file => new
            {
                file.OriginalName,
                file.OwnerType,
                file.FolderType,
                file.SourceResourceType,
                file.SourceRole,
                file.CreatedBy,
                file.TaxYear,
                file.SizeBytes,
                file.DetectedContentType,
                file.DeclaredContentType,
            })
            .HasFilter(available + " AND [RelatedCustomerId] IS NOT NULL")
            .HasDatabaseName("IX_Files_Library_Customer");

        builder
            .HasIndex(file => new
            {
                file.TenantId,
                file.OriginalName,
                file.Id,
            })
            .IncludeProperties(file => new
            {
                file.OwnerType,
                file.OwnerId,
                file.FolderType,
                file.SourceResourceType,
                file.SourceRole,
                file.RelatedCustomerId,
                file.CreatedBy,
                file.TaxYear,
                file.SizeBytes,
                file.CreatedAtUtc,
                file.DetectedContentType,
                file.DeclaredContentType,
            })
            .HasFilter(available)
            .HasDatabaseName("IX_Files_Library_Name");

        builder
            .HasIndex(file => new
            {
                file.TenantId,
                file.SourceResourceType,
                file.SourceResourceId,
            })
            .IncludeProperties(file => new { file.SourceRole, file.Status })
            .HasFilter("[SourceResourceId] IS NOT NULL")
            .HasDatabaseName("IX_Files_Source_Resource");
    }
}

/// <summary>Fase C2 — arbol de carpetas navegables (ver Domain/Folders/Folder.cs).</summary>
public sealed class FolderConfiguration : IEntityTypeConfiguration<Folder>
{
    public void Configure(EntityTypeBuilder<Folder> builder)
    {
        builder.ToTable("Folders");
        builder.HasKey(folder => folder.Id);
        builder.Property(folder => folder.TenantId).IsRequired();
        builder.Property(folder => folder.OwnerType).HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(folder => folder.Name).HasMaxLength(255).IsRequired();
        builder.Property(folder => folder.RelativePath).HasMaxLength(2048).IsRequired();
        builder.Property(folder => folder.Category).HasMaxLength(100);
        builder.Property(folder => folder.RowVersion).IsRowVersion();

        // Listar subcarpetas de un padre (raiz = ParentFolderId null).
        builder.HasIndex(folder => new
        {
            folder.TenantId,
            folder.ParentFolderId,
            folder.Name,
        });
        // Papelera de carpetas (soft-delete por batch): listar raíces borradas, restaurar/purgar por batch.
        builder.HasIndex(folder => new { folder.TenantId, folder.DeletedBatchId });
        builder.HasIndex(folder => folder.SoftDeleteExpiresAtUtc);
        // Cascadear rename/move a todo el subarbol via prefijo de RelativePath.
        builder.HasIndex(folder => new { folder.TenantId, folder.RelativePath });
        // Get-or-create por (dueno, categoria) — ver FolderCategory.cs. Filtrado a
        // Category NOT NULL: folders organizados libremente por el usuario (Category
        // null) nunca chocan entre si por este indice, solo las "anclas" de un modulo.
        builder
            .HasIndex(folder => new
            {
                folder.TenantId,
                folder.OwnerType,
                folder.OwnerId,
                folder.Category,
            })
            .IsUnique()
            .HasFilter("[Category] IS NOT NULL")
            .HasDatabaseName("IX_Folders_Owner_Category");
        // Nombre único bajo el mismo padre y dueño. Las anclas (Category) quedan fuera: el provisioner
        // las crea sin mirar el nombre y una carpeta del usuario llamada igual no debe trabar el guardado.
        builder
            .HasIndex(folder => new
            {
                folder.TenantId,
                folder.OwnerType,
                folder.OwnerId,
                folder.ParentFolderId,
                folder.Name,
            })
            .IsUnique()
            .HasFilter("[SoftDeletedAtUtc] IS NULL AND [Category] IS NULL")
            .HasDatabaseName("UX_Folders_Owner_Parent_Name");
    }
}

public sealed class TenantStorageLimitConfiguration : IEntityTypeConfiguration<TenantStorageLimit>
{
    public void Configure(EntityTypeBuilder<TenantStorageLimit> builder)
    {
        builder.ToTable("TenantStorageLimits");
        builder.HasKey(limit => limit.Id);
        builder.Property(limit => limit.TenantId).IsRequired();
        builder.Property(limit => limit.PlanCode).HasMaxLength(64).IsRequired();
        builder.Property(limit => limit.StorageProvider).HasMaxLength(32).HasDefaultValue("internal").IsRequired();
        // SP-06: con default true en la base, EF omitía el false del alta y la oficina nacía con los enlaces encendidos.
        builder.Property(limit => limit.AllowPublicShareLinks).HasDefaultValue(false);
        builder.Property(limit => limit.AllowLinkOnlyExternalShares).HasDefaultValue(false);
        builder.Property(limit => limit.RequirePasswordOnLinkShares).HasDefaultValue(true);
        builder.Property(limit => limit.MaxShareLifetimeDays).HasDefaultValue(30);
        builder.Property(limit => limit.DefaultShareLifetimeDays).HasDefaultValue(7);
        builder.Property(limit => limit.MinSharePasswordLength).HasDefaultValue(8);
        builder
            .Property(limit => limit.MaxSharePasswordAttempts)
            .HasDefaultValue(TenantStorageLimit.DefaultMaxSharePasswordAttempts);
        // Grupos de tipos del plan (entitlement); el default cubre las filas existentes hasta el próximo evento.
        builder
            .Property(limit => limit.PlanFileTypeGroups)
            .HasMaxLength(400)
            .HasDefaultValue(TaxVision.CloudStorage.Domain.FileTypes.PlatformFileAllowanceFallback.FileTypeGroups)
            .IsRequired();
        builder.Property(limit => limit.PortalFileTypeGroups).HasMaxLength(400);
        builder.Property(limit => limit.RowVersion).IsRowVersion();
        builder.HasIndex(limit => limit.TenantId).IsUnique();
    }
}

public sealed class TenantCloudConnectionConfiguration : IEntityTypeConfiguration<TenantCloudConnection>
{
    public void Configure(EntityTypeBuilder<TenantCloudConnection> builder)
    {
        builder.ToTable("TenantCloudConnections");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.TenantId).IsRequired();
        builder.Property(x => x.Provider).HasMaxLength(32).IsRequired();
        builder.Property(x => x.AccountEmail).HasMaxLength(320).IsRequired();
        builder.Property(x => x.ProtectedRefreshToken).HasMaxLength(4096).IsRequired();
        builder.Property(x => x.ConnectedByUserId);
        builder.Property(x => x.ReviewRequiredAtUtc);
        builder.Property(x => x.ReviewReason).HasMaxLength(TenantCloudConnection.ReviewReasonMaxLength);
        builder.Ignore(x => x.NeedsReview);
        builder.Ignore(x => x.IsActive);
        builder.Ignore(x => x.HoldsToken);
        // Las filas anteriores quedan Active (comportamiento heredado).
        builder
            .Property(x => x.State)
            .HasConversion<string>()
            .HasMaxLength(16)
            .HasDefaultValue(CloudConnectionState.Active)
            .HasSentinel(CloudConnectionState.Active)
            .IsRequired();
        builder.Property(x => x.StateReason).HasConversion<string>().HasMaxLength(32);
        builder.Property(x => x.SuspendedAtUtc);
        builder.Property(x => x.GraceEndsAtUtc);
        builder.Property(x => x.GraceWarningSentAtUtc);
        builder.Property(x => x.RevokedAtUtc);
        builder.Property(x => x.AdminNoticePending).HasDefaultValue(false);
        // D-93: permisos concedidos (null = conexión anterior) y aviso de reconectar.
        builder.Property(x => x.GrantedScopes).HasMaxLength(TenantCloudConnection.GrantedScopesMaxLength);
        builder.Property(x => x.ReconnectNoticeSentAtUtc);
        builder.Property(x => x.ClientId).HasMaxLength(200);
        builder.Ignore(x => x.RequiresReconnect);
        builder.Ignore(x => x.NeedsReconnectNotice);
        builder.Ignore(x => x.RefreshScopes);
        builder.Ignore(x => x.CanResume);
        builder.HasIndex(x => new { x.TenantId, x.Provider }).IsUnique();
        // Barrido de gracias vencidas.
        builder.HasIndex(x => new { x.State, x.GraceEndsAtUtc });
    }
}

public sealed class TenantStoragePolicyConfiguration : IEntityTypeConfiguration<TenantStoragePolicy>
{
    public void Configure(EntityTypeBuilder<TenantStoragePolicy> builder)
    {
        builder.ToTable("TenantStoragePolicies");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.TenantId).IsRequired();
        builder.Property(x => x.ProviderId).HasMaxLength(64).IsRequired();
        builder.Property(x => x.Mode).HasMaxLength(32).HasDefaultValue("crm").IsRequired();
        builder.Property(x => x.BackupFrequency).HasMaxLength(16);
        builder.Property(x => x.BackupTime).HasMaxLength(5);
        builder.Property(x => x.BackupTimeZoneId).HasMaxLength(128);
        // CN-08: encendido por defecto; el centinela true deja que un false explícito sí se guarde.
        builder.Property(x => x.DeleteCloudCopies).HasDefaultValue(true).HasSentinel(true);
        builder.HasIndex(x => x.TenantId).IsUnique();
    }
}

public sealed class CloudProviderOAuthStateConfiguration : IEntityTypeConfiguration<CloudProviderOAuthState>
{
    public void Configure(EntityTypeBuilder<CloudProviderOAuthState> builder)
    {
        builder.ToTable("CloudProviderOAuthStates");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.TenantId).IsRequired();
        builder.Property(x => x.InitiatedByUserId).IsRequired();
        builder.Property(x => x.ExpiresAtUtc).IsRequired();
        builder.Property(x => x.Provider).HasMaxLength(32).IsRequired();
        builder.Property(x => x.ReturnOrigin).HasMaxLength(CloudProviderOAuthState.ReturnOriginMaxLength);
        builder.Property(x => x.CodeVerifier).HasMaxLength(CloudProviderOAuthState.CodeVerifierMaxLength);
        builder.Property(x => x.ClientId).HasMaxLength(200);
        builder.HasIndex(x => x.ExpiresAtUtc);
    }
}

public sealed class TenantCloudFileCopyConfiguration : IEntityTypeConfiguration<TenantCloudFileCopy>
{
    public void Configure(EntityTypeBuilder<TenantCloudFileCopy> builder)
    {
        builder.ToTable("TenantCloudFileCopies");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.TenantId).IsRequired();
        builder.Property(x => x.FileId).IsRequired();
        builder.Property(x => x.Provider).HasMaxLength(32).IsRequired();
        builder.Property(x => x.RemoteFileId).HasMaxLength(256).IsRequired();
        builder.Property(x => x.ChecksumSha256).HasMaxLength(64).IsRequired();
        builder.Property(x => x.RemotePath).HasMaxLength(TenantCloudFileCopy.RemotePathMaxLength);
        builder.Property(x => x.LastDeleteError).HasMaxLength(TenantCloudFileCopy.LastDeleteErrorMaxLength);
        builder
            .HasIndex(x => new
            {
                x.TenantId,
                x.FileId,
                x.Provider,
            })
            .IsUnique();
    }
}

public sealed class TenantCloudFolderConfiguration : IEntityTypeConfiguration<TenantCloudFolder>
{
    public void Configure(EntityTypeBuilder<TenantCloudFolder> builder)
    {
        builder.ToTable("TenantCloudFolders");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.TenantId).IsRequired();
        builder.Property(x => x.Provider).HasMaxLength(32).IsRequired();
        builder.Property(x => x.Path).HasMaxLength(TenantCloudFolder.PathMaxLength).IsRequired();
        builder.Property(x => x.RemoteFolderId).HasMaxLength(TenantCloudFolder.RemoteFolderIdMaxLength).IsRequired();
        // Una sola fila por carpeta: dos subidas a la vez no la guardan dos veces.
        builder
            .HasIndex(x => new
            {
                x.TenantId,
                x.Provider,
                x.Path,
            })
            .IsUnique();
    }
}

/// <summary>Fase C3 — links de compartir sobre File (Folder queda para la Fase C4, ver ShareLink.ResourceType).</summary>
public sealed class ShareLinkConfiguration : IEntityTypeConfiguration<ShareLink>
{
    public void Configure(EntityTypeBuilder<ShareLink> builder)
    {
        builder.ToTable("ShareLinks");
        builder.HasKey(link => link.Id);
        builder.Property(link => link.TenantId).IsRequired();
        builder.Property(link => link.ResourceType).HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Property(link => link.TokenHash).HasMaxLength(32).IsRequired();
        builder.Property(link => link.TokenLast4).HasMaxLength(4).IsRequired();
        builder.Property(link => link.Visibility).HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(link => link.Permission).HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(link => link.PasswordHash).HasMaxLength(256);
        builder.Property(link => link.FailedPasswordAttempts).HasDefaultValue(0);
        builder.Property(link => link.Status).HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Property(link => link.RowVersion).IsRowVersion();

        // Resolver un token entrante (publico o privado) es siempre por hash, cross-tenant.
        builder.HasIndex(link => link.TokenHash).IsUnique();
        // Listar los links vigentes de un recurso (para su dueno).
        builder.HasIndex(link => new
        {
            link.TenantId,
            link.ResourceId,
            link.ResourceType,
        });
        // Fase C4 (completitud) — listar por estado dentro de un tenant (ej. "todos
        // los links Active del tenant") sin escanear la tabla completa.
        builder.HasIndex(link => new { link.TenantId, link.Status });
        // Offboarding — revocar los links que creó un empleado que se retira.
        builder.HasIndex(link => new { link.TenantId, link.CreatedByUserId });

        builder
            .HasMany(link => link.Recipients)
            .WithOne()
            .HasForeignKey(recipient => recipient.ShareLinkId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.Metadata.FindNavigation(nameof(ShareLink.Recipients))!.SetPropertyAccessMode(PropertyAccessMode.Field);
    }
}

public sealed class ShareRecipientConfiguration : IEntityTypeConfiguration<ShareRecipient>
{
    public void Configure(EntityTypeBuilder<ShareRecipient> builder)
    {
        builder.ToTable("ShareRecipients");
        builder.HasKey(recipient => recipient.Id);
        // Entidad hija agregada via ShareLink.AddXxxRecipient — el Id ya viene
        // seteado (BaseEntity lo genera al construir), asi que EF no debe
        // tratarlo como identity o emite UPDATE en vez de INSERT al agregarla
        // a la coleccion (ver guardrail de persistencia).
        builder.Property(recipient => recipient.Id).ValueGeneratedNever();

        builder.Property(recipient => recipient.ShareLinkId).IsRequired();
        builder.Property(recipient => recipient.Kind).HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Property(recipient => recipient.RecipientEmail).HasMaxLength(320);
        // SP-06: hashes SHA-256 en hexadecimal del código y del pase del destinatario externo.
        builder.Property(recipient => recipient.AccessCodeHash).HasMaxLength(64);
        builder.Property(recipient => recipient.AccessGrantHash).HasMaxLength(64);

        builder.HasIndex(recipient => new { recipient.ShareLinkId, recipient.RecipientUserId });
        builder.HasIndex(recipient => new { recipient.ShareLinkId, recipient.RecipientCustomerId });
    }
}

public sealed class StorageAccessLogConfiguration : IEntityTypeConfiguration<StorageAccessLog>
{
    public void Configure(EntityTypeBuilder<StorageAccessLog> builder)
    {
        builder.ToTable("StorageAccessLogs");
        builder.HasKey(log => log.Id);
        builder.Property(log => log.TenantId).IsRequired();
        builder.Property(log => log.Action).HasMaxLength(64).IsRequired();
        builder.Property(log => log.Outcome).HasMaxLength(32).IsRequired();
        builder.Property(log => log.IpAddress).HasMaxLength(64);
        builder.Property(log => log.UserAgent).HasMaxLength(512);
        builder.Property(log => log.CorrelationId).HasMaxLength(128).IsRequired();
        builder.Property(log => log.Details).HasMaxLength(2048);
        builder.HasIndex(log => new { log.TenantId, log.OccurredAtUtc });
        builder.HasIndex(log => new
        {
            log.TenantId,
            log.FileId,
            log.OccurredAtUtc,
        });
        builder.HasIndex(log => new
        {
            log.TenantId,
            log.ActorId,
            log.OccurredAtUtc,
        });
    }
}

/// <summary>Fase L1.3 — expedientes DMCA (ver Domain/Legal/DmcaNotice.cs).</summary>
public sealed class DmcaNoticeConfiguration : IEntityTypeConfiguration<DmcaNotice>
{
    public void Configure(EntityTypeBuilder<DmcaNotice> builder)
    {
        builder.ToTable("CloudStorageDmcaNotices");
        builder.HasKey(notice => notice.Id);
        builder.Property(notice => notice.TenantId).IsRequired();
        builder.Property(notice => notice.FileId).IsRequired();
        builder.Property(notice => notice.ClaimantName).HasMaxLength(255).IsRequired();
        builder.Property(notice => notice.ClaimantEmail).HasMaxLength(320).IsRequired();
        builder.Property(notice => notice.CopyrightedWorkDescription).HasMaxLength(2048).IsRequired();
        builder.Property(notice => notice.InfringingMaterialDescription).HasMaxLength(2048).IsRequired();
        builder.Property(notice => notice.Status).HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(notice => notice.CounterNoticeText).HasMaxLength(4096);
        builder.Property(notice => notice.ResolutionNotes).HasMaxLength(2048);
        builder.HasIndex(notice => new { notice.TenantId, notice.Id });
        // Fase L1.3 — HasActiveNoticeForFileAsync escanea por archivo dentro de un tenant.
        builder.HasIndex(notice => new
        {
            notice.TenantId,
            notice.FileId,
            notice.Status,
        });
    }
}
