namespace BuildingBlocks.Authorization;

public static class CloudStoragePermissions
{
    public const string FileView = "cloudstorage.file.view";
    public const string FileUpload = "cloudstorage.file.upload";
    public const string FileDownload = "cloudstorage.file.download";
    public const string FileDelete = "cloudstorage.file.delete";

    /// <summary>Bajar en un ZIP todos los archivos de la oficina (salida de la oficina). Solo el TenantAdmin raíz.</summary>
    public const string OfficeExport = "cloudstorage.office.export";

    /// <summary>Entrar a la biblioteca de archivos. Por sí solo no da acceso a ningún archivo: cada origen pide el suyo.</summary>
    public const string LibraryView = "cloudstorage.library.view";
    public const string ReassignFormParticipant = "cloudstorage.file.reassign_form_participant";

    /// <summary>Solo servicios (M2M): dejar bytes ya normalizados en la zona temporal de CloudStorage.</summary>
    public const string FileStage = "cloudstorage.file.stage";
    public const string SettingsManage = "cloudstorage.settings.manage";
    public const string AuditView = "cloudstorage.audit.view";
    public const string RecycleBinManage = "cloudstorage.recyclebin.manage";
    public const string FolderManage = "cloudstorage.folder.manage";
    public const string ShareCreate = "cloudstorage.share.create";
    public const string ShareRevoke = "cloudstorage.share.revoke";

    /// <summary>Otorga Upload/EditMetadata al crear un link y habilita cambiar expiracion de cualquier link del tenant.</summary>
    public const string ShareManage = "cloudstorage.share.manage";

    /// <summary>Fase L1.2 — legal hold sobre archivos del propio tenant. Peligroso (solo el admin raiz), nunca delegable.</summary>
    public const string LegalManage = "cloudstorage.legal.manage";

    /// <summary>Registrar y cerrar takedowns DMCA. Solo el equipo legal de la plataforma; un tenant nunca los ejerce.</summary>
    public const string DmcaManage = "cloudstorage.dmca.manage";

    /// <summary>Fase L1.3 — presentar contranotificacion DMCA sobre un archivo propio. Tenant-side (asignable normalmente), a diferencia de LegalManage.</summary>
    public const string DmcaCounterNotice = "cloudstorage.file.dmca_counternotice";

    /// <summary>Delegar: editar reglas de acceso a documentos solo sobre los clientes asignados al propio usuario, sin tocar los demas.</summary>
    public const string CustomerAccessManageAssigned = "cloudstorage.customer_access.manage_assigned";

    /// <summary>Admin: editar reglas de acceso a documentos sobre cualquier cliente del tenant, no solo los asignados.</summary>
    public const string CustomerAccessManageAny = "cloudstorage.customer_access.manage_any";

    /// <summary>PlatformOnly: topes de tamaño por carpeta/plan/oficina (UploadSizePolicy); ningún tenant los edita.</summary>
    public const string UploadPolicyManage = "cloudstorage.upload_policy.manage";

    /// <summary>PlatformOnly: política de moderación de contenido (T-20) y la cola de revisión de archivos marcados.</summary>
    public const string ModerationManage = "cloudstorage.moderation.manage";

    /// <summary>PlatformOnly: bloquear y conservar como prueba cualquier archivo, aunque esté disponible (PC-20).</summary>
    public const string ModerationBlock = "cloudstorage.moderation.block";
}
