namespace BuildingBlocks.Authorization;

/// <summary>
/// Permisos del microservicio Signature. Mismo patrón que
/// <see cref="NotificationPermissions"/> y <see cref="CloudStoragePermissions"/>:
/// claves punteadas en minúsculas usadas como claim "perm" en el JWT y como policy en
/// los endpoints via <c>[HasPermission(SignaturePermissions.RequestCreate)]</c>.
///
/// Los admins (TenantAdmin/PlatformAdmin) pasan siempre; el resto necesita el claim
/// específico.
/// </summary>
public static class SignaturePermissions
{
    // Solicitudes de firma
    public const string RequestCreate = "signature.request.create";
    public const string RequestRead = "signature.request.read";
    public const string RequestCancel = "signature.request.cancel";
    public const string RequestResend = "signature.request.resend";
    public const string RequestExpire = "signature.request.expire";

    // RBAC Fase 4 (RBAC_Hardening_Plan.md) — override de resource ownership: permite
    // enviar/cancelar/extender la expiración de una solicitud de OTRO usuario (por default, solo
    // su creador puede hacerlo, ver IsOwnerOrHasManageHandler). No confundir con RequestCancel
    // (capacidad general de cancelar, capa 1) ni con AllowActorTypes (capa 2) — este permiso es
    // la capa 3b, resource-based.
    public const string RequestManage = "signature.request.manage";

    // Documentos y firma
    public const string DocumentPrepare = "signature.document.prepare";
    public const string DocumentSign = "signature.document.sign";
    public const string DocumentView = "signature.document.view";
    public const string DocumentDownload = "signature.document.download";

    // Entrega al firmante (email/SMS) del documento firmado y del certificado. Separado de crear/firmar
    // para que el preparador/admin controle por-empleado (deny-layer) qué se envía hacia afuera.
    public const string DocumentSend = "signature.document.send";
    public const string DocumentAuditRead = "signature.document.audit.read";

    // Colocar/levantar retención legal (legal hold) sobre una firma. Es gobernanza que escribe estado
    // (bloquea el borrado), no una lectura — por eso no va bajo DocumentAuditRead.
    public const string LegalHoldManage = "signature.legal.manage";

    // Plantillas de firma reutilizables
    public const string TemplateCreate = "signature.template.create";
    public const string TemplateUpdate = "signature.template.update";
    public const string TemplateDelete = "signature.template.delete";

    // Configuración por tenant (retención, canales de verificación, etc.)
    public const string SettingsManage = "signature.settings.manage";

    // Firma persistente del preparador (imagen aplicada por el CRM)
    public const string PreparerManage = "signature.preparer.manage";

    // F4 — Aplicar la FIRMA PROPIA del empleado en una solicitud. Sin este permiso, el empleado
    // queda limitado a la firma de la oficina. El kill-switch de tenant
    // `AllowEmployeeOwnSignature` sigue vigente: apagado = nadie puede, aunque tenga el permiso.
    public const string SignOwn = "signature.sign_own";

    // Verificación pública de un certificado (link con token)
    public const string CertificateVerify = "signature.certificate.verify";

    // Restricciones de plan controladas por la PLATAFORMA (no exponer al SDK de tenant).
    // Solo el PlatformAdmin o un servicio interno obtiene este claim en su JWT.
    public const string PlanConstraintsManage = "signature.constraints.manage";

    // Exportar en ZIP los PDF sellados de la oficina. Solo TenantAdmin.
    public const string DocumentExport = "signature.document.export";
}
