using BuildingBlocks.Authorization;
using TaxVision.Auth.Domain.Users;

namespace TaxVision.Auth.Domain.Roles;

/// <summary>
/// Catálogo global de permisos. Los GUID son fijos y deterministas para que el
/// sembrado por migración (HasData) sea estable entre entornos.
/// </summary>
public static class PermissionCatalog
{
    // Usuarios y seguridad
    public const string UsersView = "users.view";
    public const string UsersInvite = "users.invite";
    public const string UsersManage = UserManagementPermissions.UsersManage;
    public const string UsersWorkView = UserManagementPermissions.UsersWorkView;
    public const string SessionsLocationView = UserManagementPermissions.SessionsLocationView;
    public const string UsersPasswordSendReset = "users.password.send_reset";
    public const string UsersPasswordRequireChange = "users.password.require_change";
    public const string UsersCredentialsSecure = "users.credentials.secure";
    public const string UsersMfaReset = "users.mfa.reset";
    public const string RolesManage = "roles.manage";
    public const string AuditView = "audit.view";
    public const string SettingsManage = "settings.manage";

    // billing.* = billing de SUSCRIPCIÓN SaaS (métodos de pago, plan): peligroso/admin-only por diseño
    // (RBAC Fase 2). NO confundir con invoicing.* (facturación de clientes de la firma), que es trabajo
    // operativo diario del staff — permiso aparte, no peligroso, en el bundle del empleado.
    public const string BillingView = "billing.view";
    public const string BillingManage = "billing.manage";
    public const string SubscriptionManage = "subscription.manage";

    // Facturación tenant→cliente (servicio Billing: Invoices + IssuerProfile). Operativo, no peligroso.
    public const string InvoicingView = "invoicing.view";
    public const string InvoicingManage = "invoicing.manage";
    public const string InvoicingIssuerManage = "invoicing.issuer.manage";
    public const string InvoicingStatusOverride = "invoicing.status.override";
    public const string InvoicingSummaryView = "invoicing.summary.view";
    public const string TenantDomainsManage = "tenant.domains.manage";
    public const string BrandingManage = TenantBrandingPermissions.Manage;
    public const string PlatformBrandingManage = TenantBrandingPermissions.Platform;

    // Módulos operativos
    public const string CustomersView = CustomersPermissions.View;
    public const string CustomersViewAll = CustomersPermissions.ViewAll;
    public const string CustomersManage = CustomersPermissions.Manage;
    public const string CustomersPortalSessionsLocationView = CustomersPermissions.PortalSessionsLocationView;
    public const string CustomersFiscalProfileReveal = CustomersPermissions.FiscalProfileReveal;
    public const string CustomersPreparerManage = CustomersPermissions.PreparerManage;
    public const string CustomersImport = CustomersPermissions.Import;
    public const string CustomersPortalCredentialsSendReset = CustomersPermissions.PortalCredentialsSendReset;
    public const string CustomersPortalCredentialsRequireChange = CustomersPermissions.PortalCredentialsRequireChange;
    public const string CustomersPortalCredentialsSecure = CustomersPermissions.PortalCredentialsSecure;
    public const string CustomersPortalMfaReset = CustomersPermissions.PortalMfaReset;
    public const string MobileTripsRead = MobilePermissions.TripsRead;
    public const string MobileTripsManage = MobilePermissions.TripsManage;
    public const string MobileTripsSync = MobilePermissions.TripsSync;
    public const string MobileConfigurationRead = MobilePermissions.ConfigurationRead;
    public const string MobileRatesManage = MobilePermissions.RatesManage;
    public const string MobileVehiclesRead = MobilePermissions.VehiclesRead;
    public const string MobileVehiclesManage = MobilePermissions.VehiclesManage;
    public const string MileageView = MileagePermissions.View;
    public const string FinancialImport = FinancialInsightsPermissions.Import;
    public const string FinancialView = FinancialInsightsPermissions.View;
    public const string FinancialPortalImport = FinancialInsightsPermissions.PortalImport;
    public const string DocumentsBrandingManage = DocumentsPermissions.BrandingManage;
    public const string CampaignsView = CampaignsPermissions.View;
    public const string CampaignsManage = CampaignsPermissions.Manage;
    public const string CampaignsSend = CampaignsPermissions.Send;
    public const string CampaignsSendersManage = CampaignsPermissions.SendersManage;
    public const string WalletView = WalletPermissions.View;
    public const string WalletManage = WalletPermissions.Manage;

    // CloudStorage / Media Security Gateway
    public const string CloudStorageFileView = CloudStoragePermissions.FileView;
    public const string CloudStorageFileUpload = CloudStoragePermissions.FileUpload;
    public const string CloudStorageFileDownload = CloudStoragePermissions.FileDownload;
    public const string CloudStorageLibraryView = CloudStoragePermissions.LibraryView;
    public const string CloudStorageFileDelete = CloudStoragePermissions.FileDelete;
    public const string CloudStorageReassignFormParticipant = CloudStoragePermissions.ReassignFormParticipant;
    public const string CloudStorageFileStage = CloudStoragePermissions.FileStage;
    public const string CloudStorageSettingsManage = CloudStoragePermissions.SettingsManage;
    public const string CloudStorageAuditView = CloudStoragePermissions.AuditView;
    public const string CloudStorageRecycleBinManage = CloudStoragePermissions.RecycleBinManage;
    public const string CloudStorageFolderManage = CloudStoragePermissions.FolderManage;
    public const string CloudStorageShareCreate = CloudStoragePermissions.ShareCreate;
    public const string CloudStorageShareRevoke = CloudStoragePermissions.ShareRevoke;
    public const string CloudStorageShareManage = CloudStoragePermissions.ShareManage;
    public const string CloudStorageLegalManage = CloudStoragePermissions.LegalManage;
    public const string CloudStorageDmcaManage = CloudStoragePermissions.DmcaManage;
    public const string CloudStorageDmcaCounterNotice = CloudStoragePermissions.DmcaCounterNotice;
    public const string CloudStorageCustomerAccessManageAssigned = CloudStoragePermissions.CustomerAccessManageAssigned;
    public const string CloudStorageCustomerAccessManageAny = CloudStoragePermissions.CustomerAccessManageAny;

    // Topes de tamaño de subida por carpeta/plan/oficina (UploadSizePolicy). PlatformOnly: ningún
    // tenant los edita — mismo criterio que signature.constraints.manage.
    public const string CloudStorageUploadPolicyManage = CloudStoragePermissions.UploadPolicyManage;

    // Moderación de contenido (T-20): umbrales y revisión de lo marcado. PlatformOnly, como los topes.
    public const string CloudStorageModerationManage = CloudStoragePermissions.ModerationManage;

    // Signature — firma electrónica (bounded context propio, ver microservicio Signature)
    public const string SignatureRequestCreate = SignaturePermissions.RequestCreate;
    public const string SignatureRequestRead = SignaturePermissions.RequestRead;
    public const string SignatureRequestCancel = SignaturePermissions.RequestCancel;
    public const string SignatureRequestResend = SignaturePermissions.RequestResend;
    public const string SignatureRequestExpire = SignaturePermissions.RequestExpire;
    public const string SignatureRequestManage = SignaturePermissions.RequestManage;
    public const string SignatureLegalManage = SignaturePermissions.LegalHoldManage;
    public const string SignatureDocumentPrepare = SignaturePermissions.DocumentPrepare;
    public const string SignatureDocumentSign = SignaturePermissions.DocumentSign;
    public const string SignatureDocumentView = SignaturePermissions.DocumentView;
    public const string SignatureDocumentDownload = SignaturePermissions.DocumentDownload;
    public const string SignatureDocumentSend = SignaturePermissions.DocumentSend;
    public const string SignatureDocumentAuditRead = SignaturePermissions.DocumentAuditRead;
    public const string SignatureTemplateCreate = SignaturePermissions.TemplateCreate;
    public const string SignatureTemplateUpdate = SignaturePermissions.TemplateUpdate;
    public const string SignatureTemplateDelete = SignaturePermissions.TemplateDelete;
    public const string SignatureSettingsManage = SignaturePermissions.SettingsManage;
    public const string SignaturePreparerManage = SignaturePermissions.PreparerManage;
    public const string SignatureSignOwn = SignaturePermissions.SignOwn;
    public const string SignatureCertificateVerify = SignaturePermissions.CertificateVerify;

    // Techos de plan (signature.constraints.manage) — nunca estuvo en este catálogo pese a que
    // SignatureAdminController lo exige desde que se creó: sin fila real, el chequeo de
    // [HasPermission] dependía por completo del bypass de rol (ver HasPermission() en cada
    // ClaimsPrincipalExtensions), que se retiró para TenantAdmin. Sembrado ahora con
    // PlatformOnly: true — nunca lo tiene el rol de sistema "Tenant Admin" por defecto.
    public const string SignaturePlanConstraintsManage = SignaturePermissions.PlanConstraintsManage;

    // Correspondence — inbox filtrado por customer (bounded context propio, ver microservicio
    // Correspondence). La Fase 5 registró correspondence.read; la Fase 8 agrega
    // attachment.download (disparar la descarga bajo demanda + pedir su URL firmada); la Fase 11
    // agrega compose (crear/editar/autoguardar/descartar un Draft) y reply (arrancar/reutilizar un
    // reply sobre un mensaje entrante) — independientes entre sí (plan §27); la Fase 14 agrega
    // send (enviar un Draft ya redactado, llama a Postmaster). admin se registra en una fase
    // futura, no antes (YAGNI).
    public const string CorrespondenceRead = CorrespondencePermissions.Read;
    public const string CorrespondenceAttachmentDownload = CorrespondencePermissions.AttachmentDownload;
    public const string CorrespondenceCompose = CorrespondencePermissions.Compose;
    public const string CorrespondenceReply = CorrespondencePermissions.Reply;
    public const string CorrespondenceSend = CorrespondencePermissions.Send;
    public const string CorrespondenceManage = CorrespondencePermissions.Manage;

    // Connectors — cuentas de correo conectadas (OAuth Gmail/Graph o IMAP+SMTP manual) que
    // alimentan el envío/recepción de Correspondence (bounded context propio, ver microservicio
    // Connectors). Fase 6.5 (hardening): estos dos permisos ya los exigían los controllers de
    // Connectors vía [HasPermission(...)] desde que se construyeron, pero nunca se habían
    // sembrado en este catálogo — sin fila real, ningún rol podía tenerlos asignados.
    public const string ConnectorsAccountsRead = ConnectorsPermissions.AccountsRead;
    public const string ConnectorsAccountsWrite = ConnectorsPermissions.AccountsWrite;
    public const string ConnectorsAccountsConnectOwn = ConnectorsPermissions.AccountsConnectOwn;
    public const string ConnectorsAccountsOfficeRead = ConnectorsPermissions.AccountsOfficeRead;

    // Scribe — templates/layouts de correo, event mappings y render (bounded context propio, ver
    // microservicio Scribe). Fase 10.5 (hardening): estos 9 permisos ya los exigían los 4
    // controllers de Scribe vía [HasPermission(...)] desde que se construyeron, pero nunca se
    // habían sembrado en este catálogo — mismo gap exacto que Connectors (Fase 6.5). ScribeRender
    // es distinto de los otros 8: no lo usa ningún endpoint humano, lo exige únicamente
    // RenderController ("POST /scribe/render") para el caller M2M de Notification
    // (ScribeRenderClient) — se sembró como fila real para que el token de servicio pueda llevarlo
    // como claim "perm" (ver ServiceAuth:Clients en Auth), no para que un rol humano lo reciba (ver
    // el comentario junto a su PermissionDefinition más abajo).
    public const string ScribeTemplatesRead = ScribePermissions.TemplatesRead;
    public const string ScribeTemplatesWrite = ScribePermissions.TemplatesWrite;
    public const string ScribeLayoutsRead = ScribePermissions.LayoutsRead;
    public const string ScribeLayoutsWrite = ScribePermissions.LayoutsWrite;
    public const string ScribeEventMappingsRead = ScribePermissions.EventMappingsRead;
    public const string ScribeEventMappingsWrite = ScribePermissions.EventMappingsWrite;
    public const string ScribeCampaignsRead = ScribePermissions.CampaignsRead;
    public const string ScribeCampaignsWrite = ScribePermissions.CampaignsWrite;
    public const string ScribeRender = ScribePermissions.Render;

    // SMS — envío de SMS/MMS agnóstico de proveedor (bounded context propio, microservicio Sms).
    // Lo exige "POST /sms/messages" vía [HasPermission(SmsPermissions.Send)]. A diferencia de
    // ScribeRender, sí lo reciben roles humanos (TenantAdmin/TenantEmployee) además del caller M2M
    // (un microservicio que envía SMS lo lleva como claim "perm" vía ServiceAuth:Clients de Auth).
    public const string SmsSend = SmsPermissions.Send;

    // Lectura del historial/opt-outs (endpoints GET del CRM) y gestión manual de bajas.
    public const string SmsRead = SmsPermissions.Read;
    public const string SmsManage = SmsPermissions.Manage;
    public const string SmsSendAnyNumber = SmsPermissions.SendAnyNumber;

    // Catalog — productos/servicios/categorías (microservicio Catalog). Humano-asignables: TenantAdmin
    // los recibe vía SystemRoleDefaults; los callers M2M los llevan como claim "perm" (ServiceAuth:Clients).
    public const string CatalogRead = CatalogPermissions.Read;
    public const string CatalogWrite = CatalogPermissions.Write;
    public const string CatalogDelete = CatalogPermissions.Delete;

    // Inventory — stock/proveedores/movimientos (microservicio Inventory). Humano-asignables (TenantAdmin
    // vía defaults); los callers M2M los llevan como claim "perm" (ServiceAuth:Clients).
    public const string InventoryRead = InventoryPermissions.Read;
    public const string InventoryWrite = InventoryPermissions.Write;
    public const string InventoryAdjust = InventoryPermissions.Adjust;

    // Postmaster — envío/entrega de correo, proveedores por tenant y suppression list (bounded
    // context propio, ver microservicio Postmaster). Estos 5 permisos ya los exigían los 3
    // controllers de Postmaster vía [HasPermission(...)], pero nunca se habían sembrado en este
    // catálogo. ProvidersWrite cubre también PUT /postmaster/system/provider/{code} (el proveedor
    // default de plataforma); ese endpoint ya trae su propio
    // [AllowActorTypes(ActorType.PlatformAdmin)] — no hace falta PlatformOnly aquí.
    public const string PostmasterMessagesRead = PostmasterPermissions.MessagesRead;
    public const string PostmasterSuppressionRead = PostmasterPermissions.SuppressionRead;
    public const string PostmasterSuppressionWrite = PostmasterPermissions.SuppressionWrite;
    public const string PostmasterProvidersRead = PostmasterPermissions.ProvidersRead;
    public const string PostmasterProvidersWrite = PostmasterPermissions.ProvidersWrite;

    // Notification — configuración SMTP/API, envío/historial, templates/layouts, campañas y logs
    // (bounded context propio, ver microservicio Notification). Mismo gap y mismo hallazgo que
    // Postmaster arriba: 8 de estos 9 permisos ya los exigían los 5 controllers de Notification
    // vía [HasPermission(...)], pero nunca se habían sembrado en este catálogo. LogView lo exige
    // ahora el GET de NotificationsController (historial del tenant para auditoría/soporte).
    public const string NotificationEmailSend = NotificationPermissions.EmailSend;
    public const string NotificationEmailView = NotificationPermissions.EmailView;
    public const string NotificationTemplateView = NotificationPermissions.TemplateView;
    public const string NotificationTemplateManage = NotificationPermissions.TemplateManage;
    public const string NotificationLayoutManage = NotificationPermissions.LayoutManage;
    public const string NotificationCampaignView = NotificationPermissions.CampaignView;
    public const string NotificationCampaignManage = NotificationPermissions.CampaignManage;
    public const string NotificationLogView = NotificationPermissions.LogView;
    public const string NotificationsBillingAlerts = NotificationPermissions.BillingAlerts;
    public const string NotificationsStorageAlerts = NotificationPermissions.StorageAlerts;
    public const string NotificationsSecurityTenantAlerts = NotificationPermissions.SecurityTenantAlerts;
    public const string NotificationsMailboxAlerts = NotificationPermissions.MailboxAlerts;

    // Notes — notas internas/portal sobre customers y otras entidades (bounded context propio,
    // ver microservicio Notes). Read/Manage son el uso normal de staff (Manage exige además ser
    // el autor, chequeado en Application — ver ADR-06); ViewAll es gobernanza: un TenantAdmin
    // puede leer/archivar/borrar notas ajenas, pero NUNCA editar su contenido (no hay override de
    // Manage). PortalRead es exclusivo del cliente final leyendo sus propias notas ClientVisible.
    // Reminder — recordatorios personales sobre tareas, eventos, notas o sueltos (bounded context
    // propio, microservicio Reminder). Un recordatorio pertenece siempre a un usuario del tenant,
    // así que no hay variante de portal ni permiso de gobernanza: nadie ve ni edita recordatorios
    // ajenos, y ese filtro por UserId lo aplica el handler, no el permiso.
    public const string RemindersRead = ReminderPermissions.Read;
    public const string RemindersWrite = ReminderPermissions.Write;

    public const string NotesRead = NotesPermissions.Read;
    public const string NotesManage = NotesPermissions.Manage;
    public const string NotesViewAll = NotesPermissions.ViewAll;
    public const string NotesPortalRead = NotesPermissions.PortalRead;

    // Task — trabajo interno de la firma (bounded context propio, microservicio Task). A diferencia
    // de Reminder, acá SÍ hay gobernanza: ManageAll es el override del supervisor que cierra o
    // reasigna la tarea de otro. Assign existe aparte de Write porque poner trabajo en la bandeja
    // ajena no es lo mismo que crear el propio. Sin variante de portal: el cliente final nunca ve
    // la lista de tareas — lo que le llega sale por Notification.
    public const string TasksRead = TasksPermissions.Read;
    public const string TasksWrite = TasksPermissions.Write;
    public const string TasksAssign = TasksPermissions.Assign;
    public const string TasksManageAll = TasksPermissions.ManageAll;
    public const string TasksTemplatesManage = TasksPermissions.TemplatesManage;
    public const string TasksStatusesManage = TasksPermissions.StatusesManage;
    public const string TasksClientRequestsManage = TasksPermissions.ClientRequestsManage;
    public const string TasksPortalClientRequests = TasksPermissions.PortalClientRequests;
    public const string FormTemplatesRead = TasksPermissions.FormTemplatesRead;
    public const string FormTemplatesManage = TasksPermissions.FormTemplatesManage;
    public const string FormTemplatesPublish = TasksPermissions.FormTemplatesPublish;
    public const string FormRequestsRead = TasksPermissions.FormRequestsRead;
    public const string FormRequestsManage = TasksPermissions.FormRequestsManage;
    public const string FormRequestsReview = TasksPermissions.FormRequestsReview;
    public const string FormRequestsExport = TasksPermissions.FormRequestsExport;
    public const string FormRequestsApplyProfile = TasksPermissions.FormRequestsApplyProfile;
    public const string FormSubmissionsReveal = TasksPermissions.FormSubmissionsReveal;
    public const string FormsLibraryManage = TasksPermissions.FormsLibraryManage;
    public const string FormsPlatformManage = TasksPermissions.FormsPlatformManage;
    public const string PortalForms = TasksPermissions.PortalForms;
    public const string FormTemplatesConfigureActions = TasksPermissions.FormTemplatesConfigureActions;
    public const string FormRequestsSendExternal = TasksPermissions.FormRequestsSendExternal;
    public const string FormIntakeLinksManage = TasksPermissions.FormIntakeLinksManage;
    public const string FormConsentsManage = TasksPermissions.FormConsentsManage;

    public const string CalendarRead = CalendarPermissions.Read;
    public const string CalendarWrite = CalendarPermissions.Write;
    public const string CalendarManageAll = CalendarPermissions.ManageAll;
    public const string CalendarTypesManage = CalendarPermissions.TypesManage;
    public const string CalendarAvailabilityManage = CalendarPermissions.AvailabilityManage;
    public const string CalendarPortalRead = CalendarPermissions.PortalRead;
    public const string CalendarPortalBook = CalendarPermissions.PortalBook;

    // Portal del cliente final
    public const string PortalCallsUse = PortalPermissions.CallsUse;
    public const string PortalMilesUse = PortalPermissions.MilesUse;
    public const string PortalFoldersView = PortalPermissions.FoldersView;

    // Communication — chat, llamadas, meetings (bounded context propio, ver microservicio
    // Communication). Los 18 GUID/Code de abajo YA existen como filas reales en la tabla
    // Permissions (sembradas por SQL directo en la migración AddCommunicationPermissions) —
    // se reconcilian aquí con los MISMOS GUID exactos; una migración que cambie sus metadatos
    // debe usar UpdateData (no InsertData) para estas 18 filas.
    public const string CommunicationChatStart = CommunicationPermissions.ChatStart;
    public const string CommunicationChatReply = CommunicationPermissions.ChatReply;
    public const string CommunicationChatModerate = CommunicationPermissions.ChatModerate;
    public const string CommunicationSupportOpen = CommunicationPermissions.SupportOpen;
    public const string CommunicationSupportAgent = CommunicationPermissions.SupportAgent;
    public const string CommunicationCallStart = CommunicationPermissions.CallStart;
    public const string CommunicationVideoCallStart = CommunicationPermissions.VideoCallStart;
    public const string CommunicationCallRecord = CommunicationPermissions.CallRecord;
    public const string CommunicationMeetingCreate = CommunicationPermissions.MeetingCreate;
    public const string CommunicationMeetingJoin = CommunicationPermissions.MeetingJoin;
    public const string CommunicationMeetingHost = CommunicationPermissions.MeetingHost;
    public const string CommunicationMeetingRecord = CommunicationPermissions.MeetingRecord;
    public const string CommunicationScreenshotCreate = CommunicationPermissions.ScreenshotCreate;
    public const string CommunicationGroupCreate = CommunicationPermissions.GroupCreate;
    public const string CommunicationGroupManageMembers = CommunicationPermissions.GroupManageMembers;
    public const string CommunicationNotificationRead = CommunicationPermissions.NotificationRead;
    public const string CommunicationSettingsManage = CommunicationPermissions.SettingsManage;
    public const string CommunicationAnalyticsRead = CommunicationPermissions.AnalyticsRead;

    // Capa de configuración de plataforma de Communication (valores globales, techos por oficina y
    // métricas agregadas de toda la plataforma). PlatformOnly: true — sin caso de uso tenant-propio,
    // nunca entran al rol de sistema "Tenant Admin" (mismo criterio que signature.constraints.manage).
    public const string CommunicationPlatformManage = CommunicationPermissions.PlatformManage;
    public const string CommunicationConstraintsManage = CommunicationPermissions.ConstraintsManage;
    public const string CommunicationPlatformAnalyticsRead = CommunicationPermissions.PlatformAnalyticsRead;

    // PaymentApp / PaymentClient — pagos SaaS de plataforma y pagos que un tenant cobra a sus
    // propios clientes (bounded contexts propios, ver microservicios PaymentApp/PaymentClient).
    // AdminCrossTenant (ambos) es PlatformOnly: true — su propio controller
    // (PaymentAppAdminController / PaymentClientAdminController) documenta que el tenant es un
    // filtro OPCIONAL, no una restricción, así que sin PlatformOnly cualquier TenantAdmin vería
    // pagos de cualquier otro tenant por defecto.
    public const string PaymentAppSaaSPaymentRead = PaymentAppPermissions.SaaSPaymentRead;
    public const string PaymentAppSaaSPaymentRefund = PaymentAppPermissions.SaaSPaymentRefund;
    public const string PaymentAppProviderCustomerRead = PaymentAppPermissions.ProviderCustomerRead;
    public const string PaymentAppProviderCustomerManage = PaymentAppPermissions.ProviderCustomerManage;
    public const string PaymentAppAdminCrossTenant = PaymentAppPermissions.AdminCrossTenant;

    public const string PaymentClientConfigRead = PaymentClientPermissions.ConfigRead;
    public const string PaymentClientConfigManage = PaymentClientPermissions.ConfigManage;
    public const string PaymentClientPaymentRead = PaymentClientPermissions.PaymentRead;
    public const string PaymentClientPaymentCharge = PaymentClientPermissions.PaymentCharge;
    public const string PaymentClientPaymentRefund = PaymentClientPermissions.PaymentRefund;
    public const string PaymentClientPaymentLinkRead = PaymentClientPermissions.PaymentLinkRead;
    public const string PaymentClientPaymentLinkManage = PaymentClientPermissions.PaymentLinkManage;
    public const string PaymentClientConnectAccountRead = PaymentClientPermissions.ConnectAccountRead;
    public const string PaymentClientConnectAccountOnboard = PaymentClientPermissions.ConnectAccountOnboard;
    public const string PaymentClientPayoutRead = PaymentClientPermissions.PayoutRead;
    public const string PaymentClientPayoutManage = PaymentClientPermissions.PayoutManage;
    public const string PaymentClientRecurringRead = PaymentClientPermissions.RecurringRead;
    public const string PaymentClientRecurringManage = PaymentClientPermissions.RecurringManage;
    public const string PaymentClientAdminCrossTenant = PaymentClientPermissions.AdminCrossTenant;

    // Subscription — RBAC Fase 8 (RBAC_Hardening_Plan.md): migración de [Authorize(Roles=...)] a
    // [HasPermission]. PlanChange cubre el ciclo de vida TenantAdmin-only de la suscripción base
    // del propio tenant (change-plan/activate/cancel/cancel-pending-plan-change en
    // SubscriptionsController) — IsAssignableByTenant:false (billing-adjacent, mismo criterio que
    // SubscriptionManage/BillingView) pero deliberadamente NO IsDangerous: el rol de sistema
    // TenantAdmin ya lo tenía sin restricción vía Roles="TenantAdmin", migrarlo a IsDangerous lo
    // sacaría del bundle automático y sería una regresión real (el plan exige "más permisivo, no
    // bloquea injustamente"). Suspend/Reactivate/Renew son operaciones administrativas de
    // plataforma sobre CUALQUIER tenant (antes Roles="PlatformAdmin") — PlatformOnly:true, el
    // propio bypass de PlatformAdmin en ProjectionPermissionsSource las cubre sin necesidad de
    // que entren al bundle de nadie. AdminCrossTenant cubre las 4 consultas cross-tenant de
    // Admin/AdminController (antes Roles="PlatformAdmin" a nivel de clase), mismo criterio que
    // GrowthAdminCrossTenant/PaymentAppAdminCrossTenant. SeatsManage/AddOnsManage cubren
    // SeatsController y AddOnsController completos (antes Roles="TenantAdmin" en ambos) — mismo
    // criterio IsAssignableByTenant:false/no-IsDangerous que PlanChange. AuditController reusa el
    // audit.view genérico ya existente (antes Roles="TenantAdmin,PlatformAdmin"), no necesita
    // permiso nuevo.
    public const string SubscriptionPlanChange = SubscriptionPermissions.PlanChange;
    public const string SubscriptionSuspend = SubscriptionPermissions.Suspend;
    public const string SubscriptionReactivate = SubscriptionPermissions.Reactivate;
    public const string SubscriptionRenew = SubscriptionPermissions.Renew;
    public const string SubscriptionAdminCrossTenant = SubscriptionPermissions.AdminCrossTenant;

    // D13 (plan único Enterprise): el catálogo comercial lo toca solo la plataforma; PlatformOnly lo deja fuera de
    // todo bundle de oficina y del portal.
    public const string SubscriptionCatalogManage = SubscriptionPermissions.CatalogManage;

    // Conceder o retirar una feature o un módulo por excepción a UNA oficina: aparte de cross_tenant, que basta para
    // subir un límite numérico. PlatformOnly.
    public const string SubscriptionEntitlementsGrantFeature = SubscriptionPermissions.EntitlementsGrantFeature;
    public const string SeatsManage = SubscriptionPermissions.SeatsManage;
    public const string SeatSlotGatingManage = SubscriptionPermissions.SeatSlotGatingManage;
    public const string AddOnsManage = SubscriptionPermissions.AddOnsManage;

    // Tenant — RBAC Fase 8: TenantController.Get (listado cross-tenant) y ChangeStatus (antes
    // ambos Roles="PlatformAdmin") — PlatformOnly:true, mismo criterio que Subscription arriba.
    // Create no se toca (ya usa [Authorize(Policy = "TenantRegistration")] +
    // [AuthorizedByCapabilityToken], un mecanismo de Capa 3 distinto y deliberado).
    public const string TenantStatusChange = TenantPermissions.StatusChange;
    public const string TenantListView = TenantPermissions.ListView;

    // PayFlow (Fase 17) — OnboardingAdminController: listar/inspeccionar onboardings en
    // ManualReview/ProvisioningFailed y actuar sobre ellos (resume/update-and-resume/force-complete/
    // cancel-and-refund) de CUALQUIER tenant en curso — el tenant todavía no existe en la mayoría de
    // los casos, así que "cross-tenant" ni siquiera aplica: es inherentemente PlatformOnly.
    public const string OnboardingAdminManage = "onboarding.admin.manage";

    // Growth — Codes y Referrals comparten deployment, pero conservan permisos de dominio
    // separados. AdminCrossTenant nunca se asigna a roles de tenant.
    public const string GrowthCodesRead = GrowthPermissions.CodesRead;
    public const string GrowthCodesManage = GrowthPermissions.CodesManage;
    public const string GrowthCodesIssue = GrowthPermissions.CodesIssue;
    public const string GrowthCodesActivate = GrowthPermissions.CodesActivate;
    public const string GrowthCodesRevoke = GrowthPermissions.CodesRevoke;
    public const string GrowthCodesAuditRead = GrowthPermissions.CodesAuditRead;
    public const string GrowthCodesRedemptionRead = GrowthPermissions.CodesRedemptionRead;
    public const string GrowthCodesCompensationManage = GrowthPermissions.CodesCompensationManage;
    public const string GrowthReferralsOwnRead = GrowthPermissions.ReferralsOwnRead;
    public const string GrowthReferralsCodeManage = GrowthPermissions.ReferralsCodeManage;
    public const string GrowthReferralsAdminCodeManage = GrowthPermissions.ReferralsAdminCodeManage;
    public const string GrowthReferralsProgramRead = GrowthPermissions.ReferralsProgramRead;
    public const string GrowthReferralsProgramManage = GrowthPermissions.ReferralsProgramManage;
    public const string GrowthReferralsAttributionRead = GrowthPermissions.ReferralsAttributionRead;
    public const string GrowthReferralsFraudRead = GrowthPermissions.ReferralsFraudRead;
    public const string GrowthReferralsFraudManage = GrowthPermissions.ReferralsFraudManage;
    public const string GrowthReferralsRewardRead = GrowthPermissions.ReferralsRewardRead;
    public const string GrowthReferralsRewardManage = GrowthPermissions.ReferralsRewardManage;
    public const string GrowthReferralsAuditRead = GrowthPermissions.ReferralsAuditRead;
    public const string GrowthAdminCrossTenant = GrowthPermissions.AdminCrossTenant;

    public sealed record PermissionDefinition(
        Guid Id,
        string Code,
        string Module,
        string Description,
        bool IsCustomerPortal,
        bool IsAssignableByTenant = true,
        bool PlatformOnly = false,
        // Explícito solo cuando la inferencia por defecto (ver Permission.InferAllowedActorTypes)
        // no alcanza — Fase 7 del plan anota permiso por permiso, no hace falta tocar los ~140 ya
        // sembrados de una sola vez.
        UserActorType[]? AllowedActorTypes = null,
        // RBAC Fase 2 (RBAC_Hardening_Plan.md): si es true, el rol de sistema "Tenant Admin"
        // NUNCA lo incluye por defecto, sin importar que IsCustomerPortal/PlatformOnly sean
        // false — distinto de PlatformOnly (que ya lo excluye) porque estos SÍ tienen un caso de
        // uso legítimo para un tenant, pero son de riesgo alto (auto-escalada, financiero, legal,
        // lock-out) y deben entrar por asignación explícita, no por el bundle automático. Ver
        // SystemRoleDefaults(SystemTenantAdmin) más abajo.
        bool IsDangerous = false,
        // Declarado pero sin ningún endpoint que lo exija todavía: no se concede a nadie ni se
        // ofrece en el cajón de accesos. Ver Permission.IsReserved.
        bool IsReserved = false,
        // D1 (decisión del usuario, 2026-10-19): el permiso puede ser asignado a TenantAdmin
        // (está en AllowedActorTypes), pero NO entra automáticamente al bundle del rol de
        // sistema TenantAdmin. Pensado para las 4 suscripciones de alertas de oficina: un
        // co-TenantAdmin puede suscribirse si quiere, pero no se le suscribe por defecto
        // (ruido para flotas con varios TenantAdmins). Flag code-only — no se persiste en
        // Permissions (los filtros corren desde el catálogo en memoria).
        bool ExcludeFromAdminBundle = false
    )
    {
        // CAT-F1: módulo comercial que gatea este permiso (null = transversal, siempre efectivo).
        // Backfill desde PermissionModuleMap.ModuleFor para no re-anotar los ~140 permisos a mano.
        // Esta propiedad computada se persiste vía EF HasData — la columna GatedModule en Permissions
        // es la fuente runtime de la que leen PermissionPolicyProvider y PermissionCeiling (F1.4).
        public string? GatedModule { get; init; } = BuildingBlocks.Authorization.PermissionModuleMap.ModuleFor(Code);

        // AllowedActorTypes puede quedar null en el record cuando el permiso no declara explícito —
        // se infiere con la misma regla que usa Permission.Seed. Esta vista computada vive aquí para
        // que los filtros del catálogo (SystemRoleDefaults, SystemTenantAdminRootPermissions) sean
        // null-safe sin repetir la inferencia en cada call-site.
        public UserActorType[] EffectiveAllowedActorTypes =>
            AllowedActorTypes ?? Permission.InferAllowedActorTypes(IsCustomerPortal, PlatformOnly);
    }

    public static readonly IReadOnlyList<PermissionDefinition> All =
    [
        new(new Guid("a1000000-0000-0000-0000-000000000001"), UsersView, "users", "View users", false),
        new(new Guid("a1000000-0000-0000-0000-000000000002"), UsersInvite, "users", "Invite users", false),
        new(
            new Guid("a1000000-0000-0000-0000-000000000003"),
            UsersManage,
            "users",
            "Activate, deactivate and edit users",
            false
        ),
        new(
            // Work Profile: supervisión del admin; el empleado solo lo recibe por un rol que lo incluya.
            new Guid("a1000000-0000-0000-0000-000000000228"),
            UsersWorkView,
            "users",
            "View team members' work and activity",
            false,
            AllowedActorTypes: [UserActorType.TenantAdmin, UserActorType.TenantEmployee]
        ),
        new(
            // Ubicación aproximada de las sesiones del equipo: dato personal, solo el admin por defecto.
            new Guid("9621bed4-df29-4acd-b82c-1a8a48a11391"),
            SessionsLocationView,
            "users",
            "View team members' session locations",
            false,
            AllowedActorTypes: [UserActorType.TenantAdmin, UserActorType.TenantEmployee]
        ),
        new(
            // Reservado: quien controla roles.manage puede asignar CUALQUIER rol (incluido
            // Tenant Admin) a cualquier usuario — es el vector de escalada de privilegios más
            // directo. Nunca asignable a un rol custom, solo lo tienen los roles de sistema.
            // RBAC Fase 2: IsDangerous — auto-escalada, no debe venir por default en TenantAdmin.
            new Guid("a1000000-0000-0000-0000-000000000004"),
            RolesManage,
            "users",
            "Manage roles and permissions",
            false,
            IsAssignableByTenant: false,
            IsDangerous: true
        ),
        // Administración de credenciales por la oficina: solo el TenantAdmin raíz (el "solo Owner" lo impone
        // CredentialAdministrationPolicy). Nunca en roles custom ni en el bundle del empleado.
        new(
            new Guid("a1000000-0000-0000-0000-000000000234"),
            UsersPasswordSendReset,
            "users",
            "Send or cancel a password reset link to a team member",
            false,
            IsAssignableByTenant: false,
            AllowedActorTypes: [UserActorType.TenantAdmin],
            IsDangerous: true
        ),
        new(
            new Guid("a1000000-0000-0000-0000-000000000235"),
            UsersPasswordRequireChange,
            "users",
            "Require a team member to change their password",
            false,
            IsAssignableByTenant: false,
            AllowedActorTypes: [UserActorType.TenantAdmin],
            IsDangerous: true
        ),
        new(
            new Guid("a1000000-0000-0000-0000-000000000236"),
            UsersCredentialsSecure,
            "users",
            "Secure a team member's account (sign out and force a reset)",
            false,
            IsAssignableByTenant: false,
            AllowedActorTypes: [UserActorType.TenantAdmin],
            IsDangerous: true
        ),
        new(
            new Guid("a1000000-0000-0000-0000-000000000237"),
            UsersMfaReset,
            "users",
            "Reset a team member's two-step verification",
            false,
            IsAssignableByTenant: false,
            AllowedActorTypes: [UserActorType.TenantAdmin],
            IsDangerous: true
        ),
        new(new Guid("a1000000-0000-0000-0000-000000000005"), AuditView, "audit", "View the audit log", false),
        new(
            new Guid("a1000000-0000-0000-0000-000000000006"),
            SettingsManage,
            "settings",
            "Manage office settings",
            false
        ),
        new(
            // Reservado: facturación/billing es responsabilidad exclusiva del Tenant Admin —
            // ver Subscription (fuera de alcance de este cambio, solo se marca el guardarraíl).
            // RBAC Fase 2: IsDangerous — financiero, no debe venir por default en TenantAdmin.
            // Sin efecto funcional hoy: Subscription (único consumidor conceptual de billing.*)
            // todavía usa 100% [Authorize(Roles="TenantAdmin")], no [HasPermission] — ver README
            // §41. El día que migre, este permiso ya exige asignación explícita, no automática.
            new Guid("a1000000-0000-0000-0000-000000000007"),
            BillingView,
            "billing",
            "View billing and subscription",
            false,
            IsAssignableByTenant: false,
            IsDangerous: true
        ),
        new(
            // RBAC Fase 2: IsDangerous — ver nota de BillingView (mismo caso).
            new Guid("a1000000-0000-0000-0000-000000000008"),
            BillingManage,
            "billing",
            "Manage payment methods and billing",
            false,
            IsAssignableByTenant: false,
            IsDangerous: true
        ),
        new(
            // Reservado: incluye compra/baja de asientos — impacta directamente la facturación.
            // RBAC Fase 2: IsDangerous — ver nota de BillingView (mismo caso, mismo consumidor
            // conceptual sin migrar a [HasPermission] todavía).
            new Guid("a1000000-0000-0000-0000-000000000009"),
            SubscriptionManage,
            "billing",
            "Change plan and manage the subscription",
            false,
            IsAssignableByTenant: false,
            IsDangerous: true
        ),
        // Facturación tenant→cliente (servicio Billing). A DIFERENCIA de billing.* (suscripción SaaS,
        // peligroso), esto es trabajo operativo diario: emitir/leer facturas y configurar los datos del
        // emisor. No peligroso, asignable, desde Starter — llega al TenantAdmin por el bundle automático
        // y al empleado por su array explícito. AllowedActorTypes=null infiere staff (no portal).
        new(new Guid("a1000000-0000-0000-0000-000000000180"), InvoicingView, "billing", "View client invoices", false),
        new(
            new Guid("a1000000-0000-0000-0000-000000000181"),
            InvoicingManage,
            "billing",
            "Create, issue and manage client invoices",
            false
        ),
        new(new Guid("a1000000-0000-0000-0000-000000000010"), CustomersView, "customers", "View clients", false),
        new(
            new Guid("a1000000-0000-0000-0000-0000000000c9"),
            CustomersViewAll,
            "customers",
            "View ALL clients, not only the assigned ones",
            false
        ),
        new(
            new Guid("a1000000-0000-0000-0000-000000000011"),
            CustomersManage,
            "customers",
            "Create and edit clients",
            false
        ),
        new(
            // Ubicación aproximada de las sesiones del portal de un cliente: dato personal, solo el admin por defecto.
            new Guid("8b282e03-436f-4b4b-8ad0-b15ba8122507"),
            CustomersPortalSessionsLocationView,
            "customers",
            "View clients' portal session locations",
            false,
            AllowedActorTypes: [UserActorType.TenantAdmin, UserActorType.TenantEmployee]
        ),
        new(
            // Importación masiva. NO viene en el bundle de SystemEmployee: por defecto solo el
            // administrador lo tiene. Pero es concedible a un empleado con un rol custom, y desde
            // entonces importa de verdad — `CustomerImportsController` admite TenantEmployee y deja
            // la decisión en este permiso. No confundir con CustomersManage, que el empleado sí trae.
            new Guid("a1000000-0000-0000-0000-00000000009c"),
            CustomersImport,
            "customers",
            "Bulk import clients (CSV/Excel)",
            false
        ),
        // Credenciales del portal de un cliente: mismo criterio que las de empleados; gateadas por el módulo customers.
        new(
            new Guid("a1000000-0000-0000-0000-000000000238"),
            CustomersPortalCredentialsSendReset,
            "customers",
            "Send or cancel a client portal password reset link",
            false,
            IsAssignableByTenant: false,
            AllowedActorTypes: [UserActorType.TenantAdmin],
            IsDangerous: true
        ),
        new(
            new Guid("a1000000-0000-0000-0000-000000000239"),
            CustomersPortalCredentialsRequireChange,
            "customers",
            "Require a client to change their portal password",
            false,
            IsAssignableByTenant: false,
            AllowedActorTypes: [UserActorType.TenantAdmin],
            IsDangerous: true
        ),
        new(
            new Guid("a1000000-0000-0000-0000-00000000023a"),
            CustomersPortalCredentialsSecure,
            "customers",
            "Secure a client's portal account (sign out and force a reset)",
            false,
            IsAssignableByTenant: false,
            AllowedActorTypes: [UserActorType.TenantAdmin],
            IsDangerous: true
        ),
        // D-10: el reset de MFA del cliente deja customers.manage (bundle del empleado) y pasa a este, solo admin.
        new(
            new Guid("a1000000-0000-0000-0000-00000000023b"),
            CustomersPortalMfaReset,
            "customers",
            "Reset a client's portal two-step verification",
            false,
            IsAssignableByTenant: false,
            AllowedActorTypes: [UserActorType.TenantAdmin],
            IsDangerous: true
        ),
        // Financial Insights es un módulo normal: entra al bundle del admin; el plan lo filtra por módulo.
        new(
            new Guid("a1000000-0000-0000-0000-0000000001a0"),
            FinancialImport,
            "financial_insights",
            "Import client bank statements into Financial Insights",
            false
        ),
        new(
            new Guid("a1000000-0000-0000-0000-0000000001a1"),
            FinancialView,
            "financial_insights",
            "View client Financial Insights imports and movements",
            false
        ),
        new(
            new Guid("bf063f60-2bed-46f7-8c97-e2381b6f4a01"),
            MobileTripsRead,
            "mobile",
            "Read own trips and statistics",
            true
        ),
        new(new Guid("bf063f60-2bed-46f7-8c97-e2381b6f4a02"), MobileTripsManage, "mobile", "Maintain own trips", true),
        new(
            new Guid("bf063f60-2bed-46f7-8c97-e2381b6f4a03"),
            MobileTripsSync,
            "mobile",
            "Synchronize own GPS trips",
            true
        ),
        new(
            new Guid("bf063f60-2bed-46f7-8c97-e2381b6f4a04"),
            MobileConfigurationRead,
            "mobile",
            "Read mileage configuration",
            false,
            AllowedActorTypes: [UserActorType.CustomerPortal, UserActorType.TenantAdmin, UserActorType.PlatformAdmin]
        ),
        new(
            new Guid("bf063f60-2bed-46f7-8c97-e2381b6f4a05"),
            MobileRatesManage,
            "mobile",
            "Configure office mileage estimates",
            false,
            AllowedActorTypes: [UserActorType.TenantAdmin, UserActorType.PlatformAdmin]
        ),
        new(new Guid("d73691a8-90ae-47e1-b776-118b87cc86bd"), MobileVehiclesRead, "mobile", "Read own vehicles", true),
        new(
            new Guid("3d708b3c-41cb-433e-b0b1-dd7a5cece728"),
            MobileVehiclesManage,
            "mobile",
            "Maintain own vehicles",
            true
        ),
        // Lectura del personal sobre el kilometraje de sus clientes (solo los asignados, salvo customers.view_all).
        new(
            new Guid("f49c9c30-7919-4eb8-b3b5-435fef11285e"),
            MileageView,
            "mobile",
            "View client mileage trips and routes",
            false,
            AllowedActorTypes: [UserActorType.TenantEmployee, UserActorType.TenantAdmin, UserActorType.PlatformAdmin]
        ),
        new(
            new Guid("a1000000-0000-0000-0000-0000000001a2"),
            FinancialPortalImport,
            "financial_insights",
            "The client can submit bank statements for analysis",
            true
        ),
        new(
            new Guid("a1000000-0000-0000-0000-000000000152"),
            DocumentsBrandingManage,
            "documents",
            "Configure document branding",
            false
        ),
        new(
            // Módulo "campaigns" solo disponible desde el plan Pro. Los cuatro permisos del servicio
            // separan ver, editar, enviar y administrar remitentes: antes uno solo cubría todo, así
            // que delegar "que preparen la campaña" delegaba también "que la manden a la cartera".
            new Guid("a1000000-0000-0000-0000-000000000017"),
            CampaignsManage,
            "campaigns",
            "Create and edit campaigns, contacts and lists",
            false
        ),
        new(
            // Corregir el estado de una factura a gusto de la oficina (incluso pagada → borrador) revierte pagos y toca
            // stock y cobro: no es trabajo diario del preparador. Administrativo — el TenantAdmin lo recibe por su bundle,
            // queda fuera del bundle del empleado y se puede delegar. No es IsDangerous: la oficina decide sobre SU facturación.
            new Guid("a1000000-0000-0000-0000-000000000229"),
            InvoicingStatusOverride,
            "billing",
            "Change an invoice's status freely (reverses payments when reopening a paid invoice)",
            false
        ),
        new(
            // Los totales de la oficina (cobrado, por cobrar, tiempo medio de cobro, borradores) son información
            // financiera del negocio, no trabajo diario del preparador: el owner decide quién los ve. El TenantAdmin lo
            // recibe por su bundle, queda fuera del bundle del empleado y se delega con un rol.
            new Guid("a1000000-0000-0000-0000-000000000230"),
            InvoicingSummaryView,
            "billing",
            "See the office's billing totals (collected, outstanding, average time to get paid)",
            false
        ),
        new(
            // El emisor legal (razón social, RNC/EIN, dirección fiscal) sale de invoicing.manage:
            // emitir una factura es trabajo diario del preparador, cambiar con qué identidad fiscal
            // factura la oficina no lo es. Queda administrativo — fuera del bundle del empleado.
            new Guid("a1000000-0000-0000-0000-000000000186"),
            InvoicingIssuerManage,
            "billing",
            "Edit the legal issuer on the office's invoices",
            false
        ),
        new(
            new Guid("a1000000-0000-0000-0000-000000000183"),
            CampaignsView,
            "campaigns",
            "View campaigns, contacts, lists, schedules and runs",
            false
        ),
        new(
            // Disparar o programar un envío masivo es la acción irreversible del servicio: sale de
            // campaigns.manage para poder delegar la preparación sin delegar el envío.
            new Guid("a1000000-0000-0000-0000-000000000184"),
            CampaignsSend,
            "campaigns",
            "Send or schedule a campaign",
            false
        ),
        new(
            // De quién sale el correo de la oficina es identidad, no contenido: queda administrativo
            // (fuera del bundle del empleado), igual que postmaster.providers.write.
            new Guid("a1000000-0000-0000-0000-000000000185"),
            CampaignsSendersManage,
            "campaigns",
            "Manage campaign sender profiles",
            false
        ),
        new(
            // Monedero prepago (00_Plan wallet-ledger). view = saldo/ledger/tarifas; manage = recargar.
            // Editar el catálogo de tarifas NO es permiso de tenant (PlatformAdmin, por actor-type).
            new Guid("a1000000-0000-0000-0000-000000000187"),
            WalletView,
            "wallet",
            "View wallet balance, ledger and rates",
            false
        ),
        new(
            new Guid("a1000000-0000-0000-0000-000000000188"),
            WalletManage,
            "wallet",
            "Top up the wallet balance",
            false
        ),
        new(
            // Lo exigen las rutas de llamada de Communication solo para el actor CustomerPortal
            // (equivalente en Node de HasPermissionForActor): es la palanca que el administrador
            // reconoce en el cajón de accesos del cliente para quitarle las llamadas.
            new Guid("a1000000-0000-0000-0000-000000000019"),
            PortalCallsUse,
            "portal",
            "The client can make calls",
            true
        ),
        new(
            new Guid("a1000000-0000-0000-0000-000000000021"),
            PortalFoldersView,
            "portal",
            "The client can see the folders on their profile",
            true
        ),
        new(
            // Solo abre la File Library: lo que se ve lo decide el permiso de cada origen.
            new Guid("a1000000-0000-0000-0000-000000000232"),
            CloudStorageLibraryView,
            "cloudstorage",
            "Use the file library",
            false
        ),
        new(
            // Explícito (no inferido): SystemRoleDefaults(SystemCustomerPortal) ya le otorga
            // este permiso al rol Customer Portal sembrado en cada tenant — un cliente real
            // sube/ve/descarga sus propios archivos hoy. IsCustomerPortal queda en false porque
            // el permiso NO es exclusivo de cliente (staff también lo usa) — InferAllowedActorTypes
            // no modela "compartido", así que hace falta declarar el AllowedActorTypes real acá.
            // El scope por customer_id (quién ve QUÉ archivo) lo resuelve StorageIdentity.cs, no
            // esta capa (ver Actor_Type_Authorization_Layers_Plan.md §4.1).
            new Guid("a1000000-0000-0000-0000-000000000023"),
            CloudStorageFileView,
            "cloudstorage",
            "View file details",
            false,
            AllowedActorTypes:
            [
                UserActorType.TenantEmployee,
                UserActorType.TenantAdmin,
                UserActorType.PlatformAdmin,
                UserActorType.CustomerPortal,
            ]
        ),
        new(
            // Ver nota de CloudStorageFileView — mismo caso: rol Customer Portal ya lo tiene.
            new Guid("a1000000-0000-0000-0000-000000000024"),
            CloudStorageFileUpload,
            "cloudstorage",
            "Upload files through the secure gateway",
            false,
            AllowedActorTypes:
            [
                UserActorType.TenantEmployee,
                UserActorType.TenantAdmin,
                UserActorType.PlatformAdmin,
                UserActorType.CustomerPortal,
            ]
        ),
        new(
            // Ver nota de CloudStorageFileView — mismo caso: rol Customer Portal ya lo tiene.
            new Guid("a1000000-0000-0000-0000-000000000025"),
            CloudStorageFileDownload,
            "cloudstorage",
            "Download available files",
            false,
            AllowedActorTypes:
            [
                UserActorType.TenantEmployee,
                UserActorType.TenantAdmin,
                UserActorType.PlatformAdmin,
                UserActorType.CustomerPortal,
            ]
        ),
        new(
            new Guid("a1000000-0000-0000-0000-000000000026"),
            CloudStorageFileDelete,
            "cloudstorage",
            "Delete files",
            false
        ),
        new(
            // Solo M2M: lo lleva el token de servicio por ServiceAuth:Clients (Mobile, foto del vehículo).
            // PlatformOnly y no asignable: ningún rol de oficina lo recibe; el endpoint además es solo de servicio.
            new Guid("a1000000-0000-0000-0000-00000000023d"),
            CloudStorageFileStage,
            "cloudstorage",
            "Stage already-normalized bytes in the temporary storage zone (service-to-service)",
            false,
            IsAssignableByTenant: false,
            PlatformOnly: true
        ),
        new(
            new Guid("a1000000-0000-0000-0000-000000000212"),
            CloudStorageReassignFormParticipant,
            "cloudstorage",
            "Reassign Client Forms files from an external participant to a customer",
            false,
            IsAssignableByTenant: false,
            PlatformOnly: true
        ),
        new(
            // PlatformOnly: los topes de subida son política de plataforma, no de oficina — nunca
            // entra al rol de sistema "Tenant Admin" (mismo criterio que signature.constraints.manage).
            new Guid("a1000000-0000-0000-0000-000000000216"),
            CloudStorageUploadPolicyManage,
            "cloudstorage",
            "Manage upload size policies per folder, plan and office",
            false,
            IsAssignableByTenant: false,
            PlatformOnly: true
        ),
        new(
            // PlatformOnly: revisar contenido marcado y fijar umbrales es tarea de la plataforma.
            new Guid("a1000000-0000-0000-0000-000000000217"),
            CloudStorageModerationManage,
            "cloudstorage",
            "Review flagged uploads and manage the content moderation policy",
            false,
            IsAssignableByTenant: false,
            PlatformOnly: true
        ),
        new(
            new Guid("a1000000-0000-0000-0000-000000000027"),
            CloudStorageSettingsManage,
            "cloudstorage",
            "Manage storage policies",
            false
        ),
        new(
            new Guid("a1000000-0000-0000-0000-000000000028"),
            CloudStorageAuditView,
            "cloudstorage",
            "View the file audit log",
            false
        ),
        new(
            new Guid("a1000000-0000-0000-0000-000000000065"),
            CloudStorageRecycleBinManage,
            "cloudstorage",
            "Restore and purge files from the recycle bin",
            false
        ),
        new(
            new Guid("a1000000-0000-0000-0000-000000000066"),
            CloudStorageFolderManage,
            "cloudstorage",
            "Create, rename and move folders",
            false
        ),
        new(
            new Guid("a1000000-0000-0000-0000-000000000067"),
            CloudStorageShareCreate,
            "cloudstorage",
            "Create share links for files",
            false
        ),
        new(
            new Guid("a1000000-0000-0000-0000-000000000068"),
            CloudStorageShareRevoke,
            "cloudstorage",
            "Revoke existing share links",
            false
        ),
        new(
            // Reservado: habilita otorgar permisos de Upload/EditMetadata en un
            // link publico y cambiar la expiracion de cualquier link del tenant —
            // ambos con impacto directo en la exposicion de datos fiscales.
            new Guid("a1000000-0000-0000-0000-000000000069"),
            CloudStorageShareManage,
            "cloudstorage",
            "Grant elevated access on share links and manage their expiry",
            false,
            IsAssignableByTenant: false
        ),
        new(
            // Legal hold sobre archivos del PROPIO tenant: el admin raíz sí tiene un caso de uso
            // legítimo (retener evidencia de un litigio propio), así que sigue siendo del tenant.
            // IsDangerous + no delegable: nunca llega a un rol de staff sin decisión explícita.
            // El DMCA, que antes compartía este permiso, se separó en CloudStorageDmcaManage.
            new Guid("a1000000-0000-0000-0000-000000000070"),
            CloudStorageLegalManage,
            "cloudstorage",
            "Place and lift legal holds on this office's files",
            false,
            IsAssignableByTenant: false,
            IsDangerous: true
        ),
        new(
            // Solo plataforma: registrar un takedown DMCA y cerrarlo reinstalando el archivo es
            // del equipo legal de TaxVision, que responde ante el reclamante. Un tenant nunca
            // recibe la notificación ni tiene la obligación legal de tramitarla; lo que sí le
            // corresponde es la contranotificación (CloudStorageDmcaCounterNotice).
            new Guid("a1000000-0000-0000-0000-000000000182"),
            CloudStorageDmcaManage,
            "cloudstorage",
            "Record and close DMCA takedowns for any office",
            false,
            IsAssignableByTenant: false,
            PlatformOnly: true
        ),
        new(
            // A diferencia de LegalManage, esto lo ejerce el propio tenant sobre
            // sus archivos (responder a un takedown recibido) — mismo nivel de
            // TenantAdmin-only que CloudStorageFileDelete, no de plataforma.
            // RBAC Fase 2: deliberadamente NO marcado IsDangerous, a diferencia de lo que sugería
            // el plan original — ver LegalController.SubmitCounterNotice: es la respuesta legal
            // propia del tenant a un takedown recibido sobre SU archivo, con plazos legales reales
            // (17 U.S.C. §512(g), ventana de 10-14 días hábiles). Quitarlo del default de
            // TenantAdmin dejaría a la oficina sin forma de auto-defenderse ante un DMCA sin
            // depender de PlatformAdmin — justo lo opuesto de lo que dice este mismo comentario
            // ("lo ejerce el propio tenant").
            new Guid("a1000000-0000-0000-0000-000000000071"),
            CloudStorageDmcaCounterNotice,
            "cloudstorage",
            "File a DMCA counter-notice for one of this office's files",
            false
        ),
        new(
            // Delegable al preparador: edita reglas de acceso del propio bundle de clientes (los que
            // tiene asignados), nunca los de otro preparador. El scope por asignación lo aplica el
            // handler en fase 3; este permiso solo abre la superficie. AllowedActorTypes explícito
            // para excluir PlatformAdmin y CustomerPortal — mismo criterio que NotesViewAll.
            new Guid("a1000000-0000-0000-0000-000000000189"),
            CloudStorageCustomerAccessManageAssigned,
            "cloudstorage",
            "Manage document access rules for customers assigned to the user",
            false,
            AllowedActorTypes: [UserActorType.TenantAdmin, UserActorType.TenantEmployee]
        ),
        new(
            // Admin-only, no delegable (mismo patrón que cloudstorage.share.manage): un rol custom
            // no puede incluirlo, solo llega al rol de sistema Tenant Admin vía SystemRoleDefaults.
            // PlatformAdmin se incluye para soporte sobre un tenant — mismo criterio que NotesViewAll.
            new Guid("a1000000-0000-0000-0000-000000000190"),
            CloudStorageCustomerAccessManageAny,
            "cloudstorage",
            "Manage document access rules for any customer in the tenant",
            false,
            IsAssignableByTenant: false,
            AllowedActorTypes: [UserActorType.TenantAdmin, UserActorType.PlatformAdmin]
        ),
        new(
            new Guid("a1000000-0000-0000-0000-000000000072"),
            CorrespondenceRead,
            "correspondence",
            "View the client correspondence inbox",
            false
        ),
        new(
            new Guid("a1000000-0000-0000-0000-000000000073"),
            CorrespondenceAttachmentDownload,
            "correspondence",
            "Download attachments from the correspondence inbox",
            false
        ),
        new(
            new Guid("a1000000-0000-0000-0000-000000000074"),
            CorrespondenceCompose,
            "correspondence",
            "Create, edit and discard correspondence drafts",
            false
        ),
        new(
            new Guid("a1000000-0000-0000-0000-000000000075"),
            CorrespondenceReply,
            "correspondence",
            "Reply to an incoming correspondence message",
            false
        ),
        new(
            // Enviar es una acción irreversible (llama a Postmaster, un correo real sale por el
            // proveedor conectado) — riesgo distinto de Compose/Reply, mismo criterio que separó
            // esos dos entre sí (plan §27, Fase 14).
            new Guid("a1000000-0000-0000-0000-000000000076"),
            CorrespondenceSend,
            "correspondence",
            "Send a correspondence draft that is ready to go",
            false
        ),
        new(
            // Gestión de bandeja (archivar/papelera/restaurar/purgar). Incluye la purga permanente, por
            // eso no va bajo CorrespondenceRead — mismo criterio admin-only que CloudStorageShareManage:
            // no se otorga al empleado por defecto (no está en SystemRoleDefaults(SystemEmployee)).
            new Guid("a1000000-0000-0000-0000-00000000009a"),
            CorrespondenceManage,
            "correspondence",
            "Archive, trash, restore and permanently delete correspondence",
            false
        ),
        new(
            new Guid("a1000000-0000-0000-0000-000000000077"),
            ConnectorsAccountsRead,
            "connectors",
            "View the office's connected email accounts",
            false
        ),
        new(
            // A diferencia de ConnectorsAccountsRead, conectar/reconectar/desconectar una cuenta
            // implica un intercambio OAuth real o credenciales IMAP/SMTP en texto plano — mismo
            // nivel de riesgo que un cambio de configuración de módulo (ver
            // CloudStorageSettingsManage/SignatureSettingsManage: assignable por el tenant, pero
            // no otorgado por defecto al empleado). Asignable a un rol custom si el TenantAdmin
            // decide delegarlo (a diferencia de RolesManage/BillingManage/TenantDomainsManage,
            // que son IsAssignableByTenant: false por su riesgo de escalada/facturación).
            new Guid("a1000000-0000-0000-0000-000000000078"),
            ConnectorsAccountsWrite,
            "connectors",
            "Connect, reconnect and disconnect the office's email accounts",
            false
        ),
        new(
            // Conectar/administrar SOLO el buzón personal propio (mismo riesgo que ConnectorsAccountsWrite
            // pero acotado al correo del propio empleado): assignable por el tenant para que el
            // TenantAdmin lo delegue sin dar el write completo (que administra el buzón de oficina y
            // cualquiera). No se otorga por defecto al empleado.
            new Guid("a1000000-0000-0000-0000-0000000000c7"),
            ConnectorsAccountsConnectOwn,
            "connectors",
            "Connect and manage your own personal mailbox",
            false
        ),
        new(
            // Ver el buzón de oficina y su correo. ON por defecto en el empleado; deny per-usuario.
            new Guid("a1000000-0000-0000-0000-0000000000c8"),
            ConnectorsAccountsOfficeRead,
            "connectors",
            "View the office mailbox and its mail",
            false
        ),
        new(
            new Guid("a1000000-0000-0000-0000-000000000079"),
            ScribeTemplatesRead,
            "scribe",
            "View email templates (system and this office's)",
            false
        ),
        new(
            new Guid("a1000000-0000-0000-0000-000000000080"),
            ScribeTemplatesWrite,
            "scribe",
            "Create, edit and publish email template versions",
            false
        ),
        new(
            new Guid("a1000000-0000-0000-0000-000000000082"),
            ScribeLayoutsWrite,
            "scribe",
            "Create, edit and publish email layout versions",
            false
        ),
        new(
            new Guid("a1000000-0000-0000-0000-000000000083"),
            ScribeEventMappingsRead,
            "scribe",
            "View the rules that resolve an event to a template",
            false
        ),
        new(
            // SCR-002: los mappings los gestiona solo la plataforma; Scribe rechaza además los de oficina.
            new Guid("a1000000-0000-0000-0000-000000000084"),
            ScribeEventMappingsWrite,
            "scribe",
            "Create, edit and delete the rules that resolve an event to a template",
            false,
            IsAssignableByTenant: false,
            PlatformOnly: true
        ),
        new(
            // A diferencia de los 8 permisos anteriores de este bloque, ScribeRender no lo pide
            // ningún endpoint pensado para un humano — RenderController ("POST /scribe/render")
            // solo lo llama Notification vía token de servicio M2M (ScribeRenderClient). Se
            // siembra como fila real únicamente para que ServiceAuth:Clients (Auth) pueda listarlo
            // en el Permissions de un cliente de servicio y que IssueServiceTokenHandler lo emita
            // como claim "perm" en el token. Marcado PlatformOnly: un TenantAdmin real recibe este
            // claim vía SystemRoleDefaults, y RenderController toma el TenantId del BODY (no del
            // token, para soportar el caso M2M legítimo de renderizar a nombre de tenants
            // arbitrarios) — sin PlatformOnly, cualquier TenantAdmin podía llamar POST
            // /scribe/render con el TenantId de otro tenant y leer su contenido renderizado.
            // PlatformOnly no afecta al caller M2M real: los permisos de un client de servicio
            // vienen de ServiceAuth:Clients (config), no de SystemRoleDefaults.
            new Guid("a1000000-0000-0000-0000-000000000087"),
            ScribeRender,
            "scribe",
            "Render templates (service-to-service)",
            false,
            IsAssignableByTenant: false,
            PlatformOnly: true
        ),
        // SMS — a diferencia de ScribeRender, sí es un permiso humano-asignable: un TenantAdmin lo
        // recibe vía SystemRoleDefaults (no CustomerPortal, no PlatformOnly, no Dangerous), y el
        // caller M2M lo lleva como claim "perm" vía ServiceAuth:Clients (config, no rol). El
        // endpoint "POST /sms/messages" toma el TenantId del TOKEN (no del body), así que no aplica
        // el riesgo cross-tenant que obligó a marcar ScribeRender como PlatformOnly.
        new(new Guid("a1000000-0000-0000-0000-000000000158"), SmsSend, "sms", "Send SMS and MMS messages", false),
        // Lectura del historial de SMS y opt-outs desde el CRM (endpoints GET). Humano-asignable
        // (TenantAdmin/TenantEmployee vía defaults). Mismo módulo "sms" (para el gate de addon, F2).
        new(
            new Guid("a1000000-0000-0000-0000-0000000001F0"),
            SmsRead,
            "sms",
            "View the SMS history, its status and opt-outs",
            false
        ),
        // Gestión manual del consentimiento (baja/alta de un teléfono). Administración del tenant.
        new(
            new Guid("a1000000-0000-0000-0000-0000000001F1"),
            SmsManage,
            "sms",
            "Manually manage SMS opt-outs and opt-ins",
            false
        ),
        // Un número escrito a mano se salta la cartera y la política de contacto. Administrativo: el TenantAdmin
        // lo recibe por su bundle, queda fuera del bundle del empleado y se puede delegar.
        new(
            new Guid("a1000000-0000-0000-0000-000000000231"),
            SmsSendAnyNumber,
            "sms",
            "Send SMS to numbers that are not clients",
            false
        ),
        // Catalog — productos/servicios/categorías. Humano-asignables (TenantAdmin vía defaults).
        new(
            new Guid("a1000000-0000-0000-0000-000000000159"),
            CatalogRead,
            "catalog",
            "View the product and service catalog",
            false
        ),
        new(
            new Guid("a1000000-0000-0000-0000-000000000160"),
            CatalogWrite,
            "catalog",
            "Create and edit products, services and categories",
            false
        ),
        new(
            new Guid("a1000000-0000-0000-0000-000000000161"),
            CatalogDelete,
            "catalog",
            "Delete products, services and categories",
            false
        ),
        // Inventory
        new(
            new Guid("a1000000-0000-0000-0000-000000000162"),
            InventoryRead,
            "inventory",
            "View stock, suppliers and movements",
            false
        ),
        new(
            new Guid("a1000000-0000-0000-0000-000000000163"),
            InventoryWrite,
            "inventory",
            "Manage suppliers and stock thresholds",
            false
        ),
        new(
            new Guid("a1000000-0000-0000-0000-000000000164"),
            InventoryAdjust,
            "inventory",
            "Adjust stock by recording movements",
            false
        ),
        new(
            new Guid("a1000000-0000-0000-0000-000000000029"),
            SignatureRequestCreate,
            "signature",
            "Create e-signature requests",
            false
        ),
        new(
            new Guid("a1000000-0000-0000-0000-000000000030"),
            SignatureRequestRead,
            "signature",
            "View signature requests",
            false
        ),
        new(
            new Guid("a1000000-0000-0000-0000-000000000031"),
            SignatureRequestCancel,
            "signature",
            "Cancel signature requests",
            false
        ),
        new(
            new Guid("a1000000-0000-0000-0000-000000000032"),
            SignatureRequestResend,
            "signature",
            "Resend invitations to signers",
            false
        ),
        new(
            new Guid("a1000000-0000-0000-0000-000000000033"),
            SignatureRequestExpire,
            "signature",
            "Extend the expiry of signature requests",
            false
        ),
        new(
            // RBAC Fase 4 — override de ownership: enviar/cancelar/extender solicitudes creadas
            // por OTRO usuario del tenant (por default, IsOwnerOrHasManageHandler solo deja
            // operar al creador). Mismo criterio que CloudStorageShareManage (...0069):
            // IsAssignableByTenant: false, un TenantAdmin no puede otorgárselo a un rol custom
            // libremente — solo llega vía SystemRoleDefaults.
            new Guid("a1000000-0000-0000-0000-000000000142"),
            SignatureRequestManage,
            "signature",
            "Manage signature requests created by other people in the office",
            false,
            IsAssignableByTenant: false
        ),
        new(
            new Guid("a1000000-0000-0000-0000-000000000034"),
            SignatureDocumentPrepare,
            "signature",
            "Validate and prepare documents for signing",
            false
        ),
        new(
            new Guid("a1000000-0000-0000-0000-000000000035"),
            SignatureDocumentSign,
            "signature",
            "Apply the preparer's signature to a document",
            false
        ),
        new(
            // Controla la ENTREGA hacia afuera (email/SMS del documento firmado y del certificado al
            // firmante). Separado de crear/firmar para que el preparador lo niegue por-empleado con el
            // deny-layer. Asignable por el tenant; no peligroso, no platform-only.
            new Guid("a1000000-0000-0000-0000-0000000000a0"),
            SignatureDocumentSend,
            "signature",
            "Email or text the signed document and certificate to the signers",
            false
        ),
        new(
            // Legal hold escribe estado (bloquea el borrado), no es una lectura del audit trail — por
            // eso se separa de DocumentAuditRead. Admin-only por defecto (no está en la lista Employee).
            new Guid("a1000000-0000-0000-0000-00000000009b"),
            SignatureLegalManage,
            "signature",
            "Place and lift legal holds on a signature",
            false
        ),
        new(
            new Guid("a1000000-0000-0000-0000-000000000039"),
            SignatureTemplateCreate,
            "signature",
            "Create reusable signature templates",
            false
        ),
        new(
            new Guid("a1000000-0000-0000-0000-000000000040"),
            SignatureTemplateUpdate,
            "signature",
            "Edit signature templates",
            false
        ),
        new(
            new Guid("a1000000-0000-0000-0000-000000000041"),
            SignatureTemplateDelete,
            "signature",
            "Delete signature templates",
            false
        ),
        new(
            new Guid("a1000000-0000-0000-0000-000000000042"),
            SignatureSettingsManage,
            "signature",
            "Manage the office's signature settings",
            false
        ),
        new(
            new Guid("a1000000-0000-0000-0000-000000000043"),
            SignaturePreparerManage,
            "signature",
            "Manage the preparer's saved signatures",
            false
        ),
        new(
            // F7 — Audit trail del request. El endpoint real existe en SignatureRequestsController.
            // (SignatureRequestsController.GetAuditTrail); el admin del tenant decide qué roles
            // tienen acceso al timeline del audit chain.
            new Guid("a1000000-0000-0000-0000-000000000038"),
            SignatureDocumentAuditRead,
            "signature",
            "View a signature's audit trail",
            false
        ),
        new(
            // F4 — Aplicar la firma propia del empleado. El kill-switch de tenant
            // AllowEmployeeOwnSignature sigue arriba: apagado, nadie puede aunque tenga el permiso.
            // Asignable por el tenant; sembrado por default a TenantEmployee (transición segura:
            // hoy todos pueden; el admin decide luego a quién quitárselo).
            new Guid("a1000000-0000-0000-0000-0000000000a4"),
            SignatureSignOwn,
            "signature",
            "Apply the employee's own signature to a document",
            false
        ),
        new(
            // Nunca asignable a un rol custom (escalada de billing/límites) NI al rol de sistema
            // Tenant Admin (PlatformOnly): sin caso de uso tenant-propio, es 100% exclusivo de
            // PlatformAdmin (ver SignatureAdminController.UpdateConstraints).
            // RBAC Fase 2: IsDangerous acá es redundante (PlatformOnly ya lo excluye de
            // SystemRoleDefaults(SystemTenantAdmin)) — se marca igual por consistencia
            // documental con el resto de la lista IsDangerous del plan.
            new Guid("a1000000-0000-0000-0000-000000000088"),
            SignaturePlanConstraintsManage,
            "signature",
            "Manage an office's Signature plan limits (platform only)",
            false,
            IsAssignableByTenant: false,
            PlatformOnly: true,
            IsDangerous: true
        ),
        new(
            new Guid("a1000000-0000-0000-0000-000000000063"),
            CustomersFiscalProfileReveal,
            "customers",
            "Reveal a client's full SSN/ITIN/EIN",
            false
        ),
        new(
            new Guid("a1000000-0000-0000-0000-000000000141"),
            CustomersPreparerManage,
            "customers",
            "Assign or reassign a client's preparer",
            false
        ),
        new(
            // Reservado: quien agrega/deshabilita dominios controla qué Host puede
            // autenticar como este tenant (Fase A5) — riesgo equivalente a
            // RolesManage/BillingManage. Nunca asignable a un rol custom.
            // RBAC Fase 2: IsDangerous — cambiar el subdominio impacta el login de TODOS los
            // usuarios del tenant de una sola vez, no es una acción operativa diaria.
            new Guid("a1000000-0000-0000-0000-000000000064"),
            TenantDomainsManage,
            "domains",
            "Manage the office's own domains (custom hostnames)",
            false,
            IsAssignableByTenant: false,
            IsDangerous: true
        ),
        // --- Communication (reconciliado, ver comentario arriba) ---
        new(
            // Explícito (no inferido): SystemRoleDefaults(SystemEmployee) Y
            // SystemRoleDefaults(SystemCustomerPortal) otorgan este permiso por defecto —
            // staff Y cliente lo usan hoy (mismo hallazgo que CloudStorageFileView/Upload/
            // Download en Fase 4: IsCustomerPortal=true infería CustomerPortal-only, pero un
            // TenantEmployee real también lo tiene vía el rol de sistema "Employee". Sin este
            // fix, ActorTypeRoleGuard rechaza la propia asignación del rol "Employee" a
            // cualquier TenantEmployee — encontrado en Fase 7 (catalogación explícita), antes
            // de que llegara a producción).
            new Guid("a1000000-0000-0000-0000-000000000045"),
            CommunicationChatStart,
            "communication",
            "Start chat conversations",
            true,
            AllowedActorTypes:
            [
                UserActorType.TenantEmployee,
                UserActorType.TenantAdmin,
                UserActorType.PlatformAdmin,
                UserActorType.CustomerPortal,
            ]
        ),
        new(
            // Ver nota de CommunicationChatStart — mismo caso.
            new Guid("a1000000-0000-0000-0000-000000000046"),
            CommunicationChatReply,
            "communication",
            "Reply in chat conversations",
            true,
            AllowedActorTypes:
            [
                UserActorType.TenantEmployee,
                UserActorType.TenantAdmin,
                UserActorType.PlatformAdmin,
                UserActorType.CustomerPortal,
            ]
        ),
        new(
            new Guid("a1000000-0000-0000-0000-000000000047"),
            CommunicationChatModerate,
            "communication",
            "Moderate messages in the office's conversations",
            false
        ),
        new(
            // El techo (§27) decide por módulo: este va con `comms`. Los cuatro de
            // `communication.meeting.*` piden `meetings`, que se vende aparte.
            // Explícito (no inferido): a diferencia de ChatStart/ChatReply arriba, este tiene
            // IsCustomerPortal=false (infiere staff-only), pero SystemRoleDefaults
            // (SystemCustomerPortal) también lo otorga — el cliente abre su propio chat de
            // soporte hacia el PlatformTenant. Mismo bug, sentido inverso (mismo hallazgo de
            // Fase 7 que ChatStart/ChatReply arriba).
            new Guid("a1000000-0000-0000-0000-000000000048"),
            CommunicationSupportOpen,
            "communication",
            "Open a support chat with the platform",
            false,
            AllowedActorTypes:
            [
                UserActorType.TenantEmployee,
                UserActorType.TenantAdmin,
                UserActorType.PlatformAdmin,
                UserActorType.CustomerPortal,
            ]
        ),
        new(
            new Guid("a1000000-0000-0000-0000-000000000049"),
            CommunicationSupportAgent,
            "communication",
            "Handle support chats as an agent (platform only)",
            false,
            // Solo plataforma: la bandeja de agente vive en la oficina de plataforma.
            IsAssignableByTenant: false,
            PlatformOnly: true
        ),
        new(
            // Dual-use (staff Y cliente): el cliente ahora puede LLAMAR a su preparador desde el
            // chat del portal, no solo recibir. IsCustomerPortal=false (staff-primario) pero se
            // lista CustomerPortal explícito para que el ActorTypeRoleGuard permita otorgarlo al rol
            // SystemCustomerPortal — mismo patrón que SupportOpen/ChatStart arriba.
            new Guid("a1000000-0000-0000-0000-000000000050"),
            CommunicationCallStart,
            "communication",
            "Start one-to-one audio calls",
            false,
            AllowedActorTypes:
            [
                UserActorType.TenantEmployee,
                UserActorType.TenantAdmin,
                UserActorType.PlatformAdmin,
                UserActorType.CustomerPortal,
            ]
        ),
        new(
            // Ver nota de CommunicationCallStart — mismo caso (el cliente inicia videollamada al preparador).
            new Guid("a1000000-0000-0000-0000-000000000051"),
            CommunicationVideoCallStart,
            "communication",
            "Start one-to-one video calls",
            false,
            AllowedActorTypes:
            [
                UserActorType.TenantEmployee,
                UserActorType.TenantAdmin,
                UserActorType.PlatformAdmin,
                UserActorType.CustomerPortal,
            ]
        ),
        new(
            new Guid("a1000000-0000-0000-0000-000000000052"),
            CommunicationCallRecord,
            "communication",
            "Record one-to-one calls (with a disclosure banner)",
            false
        ),
        new(
            new Guid("a1000000-0000-0000-0000-000000000053"),
            CommunicationMeetingCreate,
            "communication",
            "Create multi-party meetings",
            false
        ),
        new(
            // Ver nota de CommunicationChatStart — mismo caso (staff Y cliente lo tienen hoy).
            new Guid("a1000000-0000-0000-0000-000000000054"),
            CommunicationMeetingJoin,
            "communication",
            "Join meetings with a valid invitation",
            true,
            AllowedActorTypes:
            [
                UserActorType.TenantEmployee,
                UserActorType.TenantAdmin,
                UserActorType.PlatformAdmin,
                UserActorType.CustomerPortal,
            ]
        ),
        new(
            new Guid("a1000000-0000-0000-0000-000000000055"),
            CommunicationMeetingHost,
            "communication",
            "Host meetings (waiting room, mute all, transfer)",
            false
        ),
        new(
            new Guid("a1000000-0000-0000-0000-000000000056"),
            CommunicationMeetingRecord,
            "communication",
            "Record meetings (with a disclosure banner)",
            false
        ),
        new(
            // Ver nota de CommunicationChatStart — mismo caso (staff Y cliente lo tienen hoy).
            new Guid("a1000000-0000-0000-0000-000000000057"),
            CommunicationScreenshotCreate,
            "communication",
            "Attach screenshots, voice notes and video in chat",
            true,
            AllowedActorTypes:
            [
                UserActorType.TenantEmployee,
                UserActorType.TenantAdmin,
                UserActorType.PlatformAdmin,
                UserActorType.CustomerPortal,
            ]
        ),
        new(
            new Guid("a1000000-0000-0000-0000-000000000058"),
            CommunicationGroupCreate,
            "communication",
            "Create internal groups",
            false
        ),
        new(
            new Guid("a1000000-0000-0000-0000-000000000059"),
            CommunicationGroupManageMembers,
            "communication",
            "Manage internal group members",
            false
        ),
        new(
            // Ver nota de CommunicationChatStart — mismo caso (staff Y cliente lo tienen hoy).
            new Guid("a1000000-0000-0000-0000-000000000060"),
            CommunicationNotificationRead,
            "communication",
            "View your own in-app notifications",
            true,
            AllowedActorTypes:
            [
                UserActorType.TenantEmployee,
                UserActorType.TenantAdmin,
                UserActorType.PlatformAdmin,
                UserActorType.CustomerPortal,
            ]
        ),
        new(
            new Guid("a1000000-0000-0000-0000-000000000061"),
            CommunicationSettingsManage,
            "communication",
            "Manage the office's communication settings",
            false
        ),
        new(
            new Guid("a1000000-0000-0000-0000-000000000062"),
            CommunicationAnalyticsRead,
            "communication",
            "View the office's communication analytics",
            false
        ),
        // Capa de plataforma de Communication: PlatformOnly: true — sin caso de uso tenant-propio,
        // nunca entran al rol de sistema "Tenant Admin" (mismo criterio que signature.constraints.manage).
        new(
            new Guid("a1000000-0000-0000-0000-000000000213"),
            CommunicationPlatformManage,
            "communication",
            "Manage platform-wide communication settings",
            false,
            IsAssignableByTenant: false,
            PlatformOnly: true
        ),
        new(
            new Guid("a1000000-0000-0000-0000-000000000214"),
            CommunicationConstraintsManage,
            "communication",
            "Manage per-office communication ceilings",
            false,
            IsAssignableByTenant: false,
            PlatformOnly: true
        ),
        // Reservado hasta que exista el endpoint de métricas de plataforma (F10 del MASTER de
        // Communication): se libera entonces con UpdateData, como ReleaseApplyProfilePermission.
        new(
            new Guid("a1000000-0000-0000-0000-000000000215"),
            CommunicationPlatformAnalyticsRead,
            "communication",
            "View platform-wide communication analytics",
            false,
            IsAssignableByTenant: false,
            PlatformOnly: true,
            IsReserved: true
        ),
        // Postmaster (ver comentario junto a los const de arriba).
        new(
            new Guid("a1000000-0000-0000-0000-000000000089"),
            PostmasterMessagesRead,
            "postmaster",
            "View the office's sent email history",
            false
        ),
        new(
            new Guid("a1000000-0000-0000-0000-000000000090"),
            PostmasterSuppressionRead,
            "postmaster",
            "View the suppression list (addresses that bounced or unsubscribed)",
            false
        ),
        new(
            new Guid("a1000000-0000-0000-0000-000000000091"),
            PostmasterSuppressionWrite,
            "postmaster",
            "Add or remove addresses from the suppression list",
            false
        ),
        new(
            new Guid("a1000000-0000-0000-0000-000000000092"),
            PostmasterProvidersRead,
            "postmaster",
            "View the office's configured email provider",
            false
        ),
        new(
            new Guid("a1000000-0000-0000-0000-000000000093"),
            PostmasterProvidersWrite,
            "postmaster",
            "Configure the office's email provider (SMTP/API)",
            false
        ),
        new(
            new Guid("a1000000-0000-0000-0000-000000000095"),
            NotificationEmailSend,
            "notification",
            "Send a one-off email",
            false,
            // El envío ad hoc es solo para servicios internos; ya no se concede a personas.
            IsAssignableByTenant: false,
            IsReserved: true
        ),
        new(
            new Guid("a1000000-0000-0000-0000-000000000096"),
            NotificationEmailView,
            "notification",
            "View the sent email history",
            false
        ),
        new(
            new Guid("a1000000-0000-0000-0000-000000000097"),
            NotificationTemplateView,
            "notification",
            "View the office's email templates",
            false
        ),
        new(
            new Guid("a1000000-0000-0000-0000-000000000098"),
            NotificationTemplateManage,
            "notification",
            "Create, edit and publish the office's email templates",
            false
        ),
        new(
            new Guid("a1000000-0000-0000-0000-000000000099"),
            NotificationLayoutManage,
            "notification",
            "Manage the office's base email layouts",
            false
        ),
        new(
            new Guid("a1000000-0000-0000-0000-000000000102"),
            NotificationLogView,
            "notification",
            "View the notification history (email, SMS and in-app) for audit and support",
            false
        ),
        // Fase 4 — suscripción a alertas de oficina (segunda llave de las "dos llaves"). Staff delegables,
        // no peligrosos. D1 (2026-10-19): AllowedActorTypes incluye TenantAdmin para que un co-admin
        // pueda suscribirse por asignación explícita; ExcludeFromAdminBundle=true evita que entren al
        // bundle automático del rol de sistema TenantAdmin — el owner recibe lo obligatorio vía
        // TenantOwnerAudience (hardcode al TenantAdmin más antiguo), no por este permiso.
        new(
            new Guid("a1000000-0000-0000-0000-000000000192"),
            NotificationsBillingAlerts,
            "notification",
            "Receive office billing alerts (failed payments, payouts, subscription)",
            false,
            AllowedActorTypes: [UserActorType.TenantEmployee, UserActorType.TenantAdmin],
            ExcludeFromAdminBundle: true
        ),
        new(
            new Guid("a1000000-0000-0000-0000-000000000193"),
            NotificationsStorageAlerts,
            "notification",
            "Receive office storage alerts (quota, infected files)",
            false,
            AllowedActorTypes: [UserActorType.TenantEmployee, UserActorType.TenantAdmin],
            ExcludeFromAdminBundle: true
        ),
        new(
            new Guid("a1000000-0000-0000-0000-000000000194"),
            NotificationsSecurityTenantAlerts,
            "notification",
            "Receive office security alerts",
            false,
            AllowedActorTypes: [UserActorType.TenantEmployee, UserActorType.TenantAdmin],
            ExcludeFromAdminBundle: true
        ),
        new(
            new Guid("a1000000-0000-0000-0000-000000000195"),
            NotificationsMailboxAlerts,
            "notification",
            "Receive office mailbox alerts (reconnect, sync issues)",
            false,
            AllowedActorTypes: [UserActorType.TenantEmployee, UserActorType.TenantAdmin],
            ExcludeFromAdminBundle: true
        ),
        // PaymentApp (ver comentario junto a los const de arriba).
        new(
            new Guid("a1000000-0000-0000-0000-000000000103"),
            PaymentAppSaaSPaymentRead,
            "payment_app",
            "View the office's own SaaS payments (subscription, seats and add-ons)",
            false
        ),
        new(
            // Solo plataforma: un tenant nunca se reembolsa su propia suscripción.
            new Guid("a1000000-0000-0000-0000-000000000104"),
            PaymentAppSaaSPaymentRefund,
            "payment_app",
            "Refund a SaaS payment for any office (platform support)",
            false,
            IsAssignableByTenant: false,
            PlatformOnly: true
        ),
        new(
            new Guid("a1000000-0000-0000-0000-000000000105"),
            PaymentAppProviderCustomerRead,
            "payment_app",
            "View the office's saved payment method",
            false
        ),
        new(
            new Guid("a1000000-0000-0000-0000-000000000106"),
            PaymentAppProviderCustomerManage,
            "payment_app",
            "Manage the office's saved payment method",
            false
        ),
        new(
            new Guid("a1000000-0000-0000-0000-000000000107"),
            PaymentAppAdminCrossTenant,
            "payment_app",
            "View SaaS payments for ANY office, including suspended ones (platform only)",
            false,
            IsAssignableByTenant: false,
            PlatformOnly: true
        ),
        // PaymentClient (ver comentario junto a los const de arriba).
        new(
            new Guid("a1000000-0000-0000-0000-000000000108"),
            PaymentClientConfigRead,
            "payment_client",
            "View the office's payment processing setup",
            false
        ),
        new(
            new Guid("a1000000-0000-0000-0000-000000000109"),
            PaymentClientConfigManage,
            "payment_client",
            "Configure the office's payment processing mode and credentials",
            false
        ),
        new(
            new Guid("a1000000-0000-0000-0000-000000000110"),
            PaymentClientPaymentRead,
            "payment_client",
            "View the payments the office collected from its clients",
            false
        ),
        new(
            new Guid("a1000000-0000-0000-0000-000000000111"),
            PaymentClientPaymentCharge,
            "payment_client",
            "Charge a payment to one of the office's clients",
            false
        ),
        new(
            new Guid("a1000000-0000-0000-0000-000000000113"),
            PaymentClientPaymentLinkRead,
            "payment_client",
            "View the office's payment links",
            false
        ),
        new(
            new Guid("a1000000-0000-0000-0000-000000000114"),
            PaymentClientPaymentLinkManage,
            "payment_client",
            "Create and manage the office's payment links",
            false
        ),
        new(
            new Guid("a1000000-0000-0000-0000-000000000115"),
            PaymentClientConnectAccountRead,
            "payment_client",
            "View the status of the office's Stripe Connect account",
            false
        ),
        new(
            new Guid("a1000000-0000-0000-0000-000000000116"),
            PaymentClientConnectAccountOnboard,
            "payment_client",
            "Start onboarding for the office's Stripe Connect account",
            false
        ),
        new(
            new Guid("a1000000-0000-0000-0000-000000000117"),
            PaymentClientPayoutRead,
            "payment_client",
            "View the office's scheduled payouts",
            false
        ),
        new(
            new Guid("a1000000-0000-0000-0000-000000000118"),
            PaymentClientPayoutManage,
            "payment_client",
            "Manage the office's payout schedule",
            false
        ),
        new(
            new Guid("a1000000-0000-0000-0000-000000000119"),
            PaymentClientRecurringRead,
            "payment_client",
            "View the office's recurring payments",
            false
        ),
        new(
            new Guid("a1000000-0000-0000-0000-000000000120"),
            PaymentClientRecurringManage,
            "payment_client",
            "Create and manage the office's recurring payments",
            false
        ),
        new(
            new Guid("a1000000-0000-0000-0000-000000000121"),
            PaymentClientAdminCrossTenant,
            "payment_client",
            "View payments for ANY office, including suspended ones (platform only)",
            false,
            IsAssignableByTenant: false,
            PlatformOnly: true
        ),
        new(
            new Guid("a1000000-0000-0000-0000-000000000122"),
            BrandingManage,
            "branding",
            "Manage the office's logo and branding",
            false
        ),
        // --- Giftcards (Codes) — SOLO la compañía (PlatformAdmin) las crea y administra: afectan
        // suscripciones y planes. Ningún rol de tenant recibe codes.* (antes Tenant Admin tenía
        // read/manage/activate/revoke por defecto). Canjear una giftcard es escribir el código en el
        // alta (público, rate-limited), no un permiso. Mismo criterio PlatformOnly que
        // growth.admin.cross_tenant: el PlatformAdmin pasa siempre HasPermission por su actor type.
        new(
            new Guid("a1000000-0000-0000-0000-000000000123"),
            GrowthCodesRead,
            "codes",
            "View giftcards and promotional codes (platform only)",
            false,
            IsAssignableByTenant: false,
            PlatformOnly: true
        ),
        new(
            new Guid("a1000000-0000-0000-0000-000000000124"),
            GrowthCodesManage,
            "codes",
            "Create and edit giftcards and promotional codes (platform only)",
            false,
            IsAssignableByTenant: false,
            PlatformOnly: true
        ),
        new(
            new Guid("a1000000-0000-0000-0000-000000000126"),
            GrowthCodesActivate,
            "codes",
            "Activate giftcards and promotional codes (platform only)",
            false,
            IsAssignableByTenant: false,
            PlatformOnly: true
        ),
        new(
            new Guid("a1000000-0000-0000-0000-000000000127"),
            GrowthCodesRevoke,
            "codes",
            "Revoke giftcards and promotional codes (platform only)",
            false,
            IsAssignableByTenant: false,
            PlatformOnly: true
        ),
        new(
            new Guid("a1000000-0000-0000-0000-000000000223"),
            GrowthCodesRedemptionRead,
            "codes",
            "View who redeemed a giftcard and the discount applied (platform only)",
            false,
            IsAssignableByTenant: false,
            PlatformOnly: true
        ),
        new(
            // Soporte de la plataforma sobre los códigos de referido de las oficinas: listar, generar y revocar.
            new Guid("a1000000-0000-0000-0000-000000000224"),
            GrowthReferralsAdminCodeManage,
            "referrals",
            "List, generate and revoke any office's referral code (platform only)",
            false,
            IsAssignableByTenant: false,
            PlatformOnly: true
        ),
        new(
            // Revisión de premios: ver la cola, retener, dar el visto bueno o rechazar un premio de referido.
            new Guid("a1000000-0000-0000-0000-000000000225"),
            GrowthReferralsRewardManage,
            "referrals",
            "Review referral rewards: hold, release or reject (platform only)",
            false,
            IsAssignableByTenant: false,
            PlatformOnly: true
        ),
        // --- Referidos: el referido no recibe nada; el REFERIDOR gana un % del plan en su Wallet. ---
        new(
            // Ver el código propio, copiarlo y compartirlo (el envío registra su canal). No lo modifica:
            // generar/regenerar es referrals.code.manage. Entra al bundle del Employee (solo ve/copia).
            new Guid("a1000000-0000-0000-0000-000000000131"),
            GrowthReferralsOwnRead,
            "referrals",
            "View, copy and share your office's referral code",
            false
        ),
        new(
            new Guid("a1000000-0000-0000-0000-000000000227"),
            GrowthReferralsProgramRead,
            "referrals",
            "View the referral program terms",
            false
        ),
        new(
            new Guid("a1000000-0000-0000-0000-000000000222"),
            GrowthReferralsProgramManage,
            "referrals",
            "Create, version, activate and suspend the referral program (platform only)",
            false,
            IsAssignableByTenant: false,
            PlatformOnly: true
        ),
        new(
            // Generar o regenerar el código propio. Por defecto solo Tenant Admin (el Employee no lo recibe en su
            // bundle explícito); al generar uno nuevo el anterior queda revocado. Lo exige POST codes/regenerate.
            new Guid("a1000000-0000-0000-0000-000000000226"),
            GrowthReferralsCodeManage,
            "referrals",
            "Generate and regenerate the office's referral code",
            false
        ),
        new(
            // Ver mis referidos (invitaciones, historial de envíos) y el premio ganado/pendiente. Solo lectura;
            // lo exigen GET referrals/invites, /shares y /rewards. No depende del plan (el saldo vive en Wallet).
            new Guid("a1000000-0000-0000-0000-000000000221"),
            GrowthReferralsRewardRead,
            "referrals",
            "View the office's referrals, share history and referral rewards",
            false
        ),
        new(
            new Guid("a1000000-0000-0000-0000-000000000140"),
            GrowthAdminCrossTenant,
            "growth",
            "Operate Growth resources for any office (platform only)",
            false,
            IsAssignableByTenant: false,
            PlatformOnly: true
        ),
        // --- Subscription (RBAC Fase 8, ver comentario junto a los const de arriba) ---
        new(
            new Guid("a1000000-0000-0000-0000-000000000143"),
            SubscriptionPlanChange,
            "subscription",
            "Change plan, activate, cancel and manage the office's subscription",
            false,
            IsAssignableByTenant: false
        ),
        new(
            new Guid("a1000000-0000-0000-0000-000000000144"),
            SubscriptionSuspend,
            "subscription",
            "Suspend any office's subscription (platform only)",
            false,
            IsAssignableByTenant: false,
            PlatformOnly: true
        ),
        new(
            new Guid("a1000000-0000-0000-0000-000000000145"),
            SubscriptionReactivate,
            "subscription",
            "Reactivate any office's subscription (platform only)",
            false,
            IsAssignableByTenant: false,
            PlatformOnly: true
        ),
        new(
            new Guid("a1000000-0000-0000-0000-000000000146"),
            SubscriptionRenew,
            "subscription",
            "Manually renew any office's subscription (platform only)",
            false,
            IsAssignableByTenant: false,
            PlatformOnly: true
        ),
        new(
            new Guid("a1000000-0000-0000-0000-000000000147"),
            SubscriptionAdminCrossTenant,
            "subscription",
            "View upcoming renewals, expired seats and past-due subscriptions for ANY office, and force an entitlements recalculation (platform only)",
            false,
            IsAssignableByTenant: false,
            PlatformOnly: true
        ),
        new(
            new Guid("a1000000-0000-0000-0000-000000000220"),
            SubscriptionCatalogManage,
            "subscription",
            "Edit the plan catalog: plans, editions, sale status, add-ons, modules, rate limits and seat prices (platform only)",
            false,
            IsAssignableByTenant: false,
            PlatformOnly: true
        ),
        new(
            new Guid("a1000000-0000-0000-0000-00000000023c"),
            SubscriptionEntitlementsGrantFeature,
            "subscription",
            "Grant or remove a feature or a module for ONE office through an override (platform only)",
            false,
            IsAssignableByTenant: false,
            PlatformOnly: true
        ),
        new(
            new Guid("a1000000-0000-0000-0000-000000000148"),
            SeatsManage,
            "seats",
            "Buy, assign, release, reassign and renew the office's seats",
            false,
            IsAssignableByTenant: false
        ),
        new(
            new Guid("a1000000-0000-0000-0000-000000000149"),
            AddOnsManage,
            "addons",
            "Buy, cancel and renew the office's add-ons",
            false,
            IsAssignableByTenant: false
        ),
        // --- Tenant (RBAC Fase 8, ver comentario junto a los const de arriba) ---
        new(
            new Guid("a1000000-0000-0000-0000-000000000150"),
            TenantStatusChange,
            "tenant",
            "Change any office's status (platform only)",
            false,
            IsAssignableByTenant: false,
            PlatformOnly: true
        ),
        new(
            new Guid("a1000000-0000-0000-0000-000000000151"),
            TenantListView,
            "tenant",
            "List every office on the platform (platform only)",
            false,
            IsAssignableByTenant: false,
            PlatformOnly: true
        ),
        new(
            new Guid("a1000000-0000-0000-0000-000000000153"),
            OnboardingAdminManage,
            "onboarding",
            "Review and resolve onboardings stuck in manual review or provisioning failure for any office",
            false,
            IsAssignableByTenant: false,
            PlatformOnly: true
        ),
        new(new Guid("a1000000-0000-0000-0000-000000000154"), NotesRead, "notes", "View notes", false),
        new(
            // ADR-06: Manage cubre crear/editar/pin/color/visibilidad/adjuntar — la regla "solo
            // el propio autor" NO vive acá (Permission no modela ownership), la aplica el handler
            // (note.CreatedByUserId == actorUserId) en Application, igual que Correspondence Draft.
            new Guid("a1000000-0000-0000-0000-000000000155"),
            NotesManage,
            "notes",
            "Create, edit, archive, restore and attach files to your own notes",
            false
        ),
        new(
            // Gobernanza (ADR-06): un TenantAdmin/PlatformAdmin puede leer, archivar o borrar
            // notas de CUALQUIER autor del tenant — nunca editar su contenido (eso exige ser el
            // autor vía NotesManage). Explícitamente sin TenantEmployee: leer notas ajenas no es
            // parte del bundle por defecto de un empleado.
            new Guid("a1000000-0000-0000-0000-000000000156"),
            NotesViewAll,
            "notes",
            "View, archive and delete notes from anyone in the office",
            false,
            AllowedActorTypes: [UserActorType.TenantAdmin, UserActorType.PlatformAdmin]
        ),
        new(
            // IsCustomerPortal:true → InferAllowedActorTypes ya limita esto a [CustomerPortal]
            // (ver Permission.InferAllowedActorTypes) — el cliente final solo ve sus propias
            // notas con Visibility=ClientVisible, filtro que aplica el handler, no este permiso.
            new Guid("a1000000-0000-0000-0000-000000000157"),
            NotesPortalRead,
            "notes",
            "The client can read the notes marked as visible to them",
            true
        ),
        // Reminder — sin AllowedActorTypes explícito a propósito: la inferencia por defecto de
        // Permission da [TenantEmployee, TenantAdmin, PlatformAdmin], que es exactamente lo que
        // pide el diseño. Marcarlo a mano sería duplicar la regla y arriesgarse a que se desincronice.
        new(new Guid("a1000000-0000-0000-0000-000000000165"), RemindersRead, "reminders", "View your reminders", false),
        new(
            new Guid("a1000000-0000-0000-0000-000000000166"),
            RemindersWrite,
            "reminders",
            "Create, reschedule, snooze, dismiss and cancel your reminders",
            false
        ),
        // Task — los cinco sin AllowedActorTypes explícito, incluido ManageAll. La inferencia por
        // defecto da [TenantEmployee, TenantAdmin, PlatformAdmin] y eso es lo correcto acá, a
        // diferencia de NotesViewAll (que sí excluye a TenantEmployee): en una firma fiscal el
        // supervisor que revisa y desatasca es normalmente un preparador senior, no el admin del
        // tenant. Restringirlo a TenantAdmin dejaría al override sin poder otorgarse nunca a quien
        // de verdad lo ejerce. Lo que sí se hace es dejarlo FUERA del bundle por defecto del
        // empleado: se otorga por rol explícito.
        new(new Guid("a1000000-0000-0000-0000-000000000167"), TasksRead, "tasks", "View tasks", false),
        new(
            new Guid("a1000000-0000-0000-0000-000000000168"),
            TasksWrite,
            "tasks",
            "Create, edit, close and reopen your own or assigned tasks",
            false
        ),
        new(
            new Guid("a1000000-0000-0000-0000-000000000169"),
            TasksAssign,
            "tasks",
            "Assign a task to someone else in the office",
            false
        ),
        new(
            new Guid("a1000000-0000-0000-0000-000000000170"),
            TasksManageAll,
            "tasks",
            "Close, edit or reassign anyone's task (supervision)",
            false
        ),
        new(
            new Guid("a1000000-0000-0000-0000-000000000171"),
            TasksTemplatesManage,
            "tasks",
            "Create and edit the firm's task templates",
            false
        ),
        new(
            new Guid("a1000000-0000-0000-0000-000000000233"),
            TasksStatusesManage,
            "tasks",
            "Manage the office's task statuses",
            false
        ),
        new(
            new Guid("a1000000-0000-0000-0000-000000000172"),
            TasksClientRequestsManage,
            "tasks",
            "Ask clients for documents and close what they send",
            false
        ),
        new(
            new Guid("a1000000-0000-0000-0000-000000000174"),
            CalendarRead,
            "calendar",
            "View the calendar and check availability",
            false
        ),
        new(
            new Guid("a1000000-0000-0000-0000-000000000175"),
            CalendarWrite,
            "calendar",
            "Create, move and cancel your own appointments",
            false
        ),
        // No anula ADR-C-09: el agregado sigue exigiendo organizador. Permite actuar como tal.
        new(
            new Guid("a1000000-0000-0000-0000-000000000176"),
            CalendarManageAll,
            "calendar",
            "Reorganize other people's schedules as the organizer (supervision)",
            false
        ),
        new(
            new Guid("a1000000-0000-0000-0000-000000000177"),
            CalendarTypesManage,
            "calendar",
            "Define the firm's appointment types",
            false
        ),
        // Restituido (Calendar B4): el horario y los bloqueos propios van con calendar.write; este es
        // para los de otra persona y la política de reserva del portal. Mismo id que antes.
        new(
            new Guid("a1000000-0000-0000-0000-000000000178"),
            CalendarAvailabilityManage,
            "calendar",
            "Manage the team's availability and the client booking policy",
            false
        ),
        // Calendar en el portal (D-CAL-H): del cliente, nunca del equipo.
        new(
            new Guid("a1000000-0000-0000-0000-000000000218"),
            CalendarPortalRead,
            "calendar",
            "The client sees their appointments in the portal",
            true
        ),
        new(
            new Guid("a1000000-0000-0000-0000-000000000219"),
            CalendarPortalBook,
            "calendar",
            "The client books, cancels and reschedules their own appointments",
            true
        ),
        // El unico de este modulo cuyo destinatario esta fuera de la firma: el cliente ve su lista
        // de pedidos, no la tarea interna de la que salieron.
        new(
            new Guid("a1000000-0000-0000-0000-000000000173"),
            TasksPortalClientRequests,
            "tasks",
            "The client sees their requests and uploads what they're asked for",
            true
        ),
        // Client Forms.
        new(
            new Guid("a1000000-0000-0000-0000-000000000196"),
            FormTemplatesRead,
            "tasks",
            "View client form templates, versions and the template library.",
            false
        ),
        new(
            new Guid("a1000000-0000-0000-0000-000000000197"),
            FormTemplatesManage,
            "tasks",
            "Create and edit client form templates.",
            false
        ),
        new(
            new Guid("a1000000-0000-0000-0000-000000000198"),
            FormTemplatesPublish,
            "tasks",
            "Publish new versions of client form templates.",
            false
        ),
        new(
            new Guid("a1000000-0000-0000-0000-000000000199"),
            FormRequestsRead,
            "tasks",
            "View client form requests and the answers of assigned clients.",
            false
        ),
        new(
            new Guid("a1000000-0000-0000-0000-000000000200"),
            FormRequestsManage,
            "tasks",
            "Assign, cancel and remind client forms.",
            false
        ),
        new(
            new Guid("a1000000-0000-0000-0000-000000000201"),
            FormRequestsReview,
            "tasks",
            "Review submitted client forms, request changes and complete them.",
            false
        ),
        new(
            new Guid("a1000000-0000-0000-0000-000000000202"),
            FormRequestsExport,
            "tasks",
            "Run reports and export client form answers.",
            false
        ),
        new(
            new Guid("a1000000-0000-0000-0000-000000000203"),
            FormRequestsApplyProfile,
            "tasks",
            "Apply approved client form answers to the client profile.",
            false
        ),
        new(
            new Guid("a1000000-0000-0000-0000-000000000204"),
            FormSubmissionsReveal,
            "tasks",
            "Reveal sensitive tax identifiers submitted in client forms.",
            false
        ),
        new(
            new Guid("a1000000-0000-0000-0000-000000000205"),
            FormsLibraryManage,
            "tasks",
            "Manage the TaxVision client form library.",
            false,
            IsAssignableByTenant: false,
            PlatformOnly: true,
            IsReserved: true
        ),
        new(
            new Guid("a1000000-0000-0000-0000-000000000206"),
            FormsPlatformManage,
            "tasks",
            "Enable client forms for tenants.",
            false,
            IsAssignableByTenant: false,
            PlatformOnly: true
        ),
        new(
            new Guid("a1000000-0000-0000-0000-000000000207"),
            PortalForms,
            "tasks",
            "Complete forms requested by the tax office in the client portal.",
            true
        ),
        new(
            new Guid("a1000000-0000-0000-0000-000000000208"),
            FormTemplatesConfigureActions,
            "tasks",
            "Configure data mapping and post-submission actions for client form templates.",
            false
        ),
        new(
            new Guid("a1000000-0000-0000-0000-000000000209"),
            FormRequestsSendExternal,
            "tasks",
            "Send client forms to people who are not registered clients yet.",
            false
        ),
        new(
            new Guid("a1000000-0000-0000-0000-000000000210"),
            FormIntakeLinksManage,
            "tasks",
            "Manage public intake links for client forms.",
            false
        ),
        new(
            new Guid("a1000000-0000-0000-0000-000000000211"),
            FormConsentsManage,
            "tasks",
            "Manage consent notices used in client forms.",
            false
        ),
        // Marca del SISTEMA: solo PlatformAdmin. PlatformOnly excluye este permiso del bundle del
        // rol "Tenant Admin"; IsAssignableByTenant: false impide que un rol custom lo incluya.
        new(
            new Guid("a1000000-0000-0000-0000-000000000179"),
            PlatformBrandingManage,
            "branding",
            "Manage the platform's own brand (default colors, logo and favicon)",
            false,
            IsAssignableByTenant: false,
            PlatformOnly: true
        ),
        new(
            new Guid("a1000000-0000-0000-0000-000000000191"),
            SeatSlotGatingManage,
            "seats",
            "Review and reorder the office's deterministic staff seat slots",
            false,
            IsAssignableByTenant: false,
            AllowedActorTypes: [UserActorType.TenantAdmin]
        ),
    ];

    private static readonly Dictionary<string, Guid> IdsByCode = All.ToDictionary(
        definition => definition.Code,
        definition => definition.Id
    );

    public static Guid IdOf(string code) => IdsByCode[code];

    // Comms de doble uso: marcados IsCustomerPortal=true (staff Y cliente los usan), pero un
    // TenantAdmin/Owner real también los necesita. El filtro !IsCustomerPortal de los sets del
    // admin los excluía, dejando al Owner sin poder iniciar/responder chats, unirse a reuniones,
    // adjuntar archivos ni leer sus notificaciones. Se re-agregan explícitos, igual que ya se hace
    // para el rol Employee.
    private static readonly string[] TenantAdminCommunicationExtras =
    [
        CommunicationChatStart,
        CommunicationChatReply,
        CommunicationMeetingJoin,
        CommunicationScreenshotCreate,
        CommunicationNotificationRead,
    ];

    /// <summary>Permisos por defecto de cada rol de sistema.</summary>
    public static IReadOnlyCollection<string> SystemRoleDefaults(string systemRoleName) =>
        systemRoleName switch
        {
            // PlatformOnly se excluye acá — el TenantAdmin nunca lo recibe por defecto, sin
            // importar qué se agregue al catálogo en el futuro (ver Permission.PlatformOnly).
            // RBAC Fase 2: IsDangerous también se excluye — a diferencia de PlatformOnly (sin
            // caso de uso tenant-propio), estos SÍ tienen un caso de uso legítimo para un
            // TenantAdmin, pero de riesgo alto (auto-escalada/financiero/legal/lock-out) y deben
            // entrar por asignación explícita, no por el bundle automático. Antes de esta fase,
            // un permiso nuevo con IsCustomerPortal:false/PlatformOnly:false entraba
            // automáticamente al set del TenantAdmin sin importar su riesgo real.
            // A7: IsReserved también se excluye. Un reservado no gatea nada todavía; concederlo por
            // defecto lo haría aparecer como un acceso real que el administrador cree estar dando.
            Role.SystemTenantAdmin => All.Where(definition =>
                    !definition.IsCustomerPortal
                    && !definition.PlatformOnly
                    && !definition.IsDangerous
                    && !definition.IsReserved
                    // D1 — opt-in explícito: un permiso con esta bandera puede asignarse a
                    // TenantAdmin pero no entra al bundle automático. Evita que un co-admin
                    // reciba suscripciones de ruido (billing/storage/security/mailbox alerts).
                    && !definition.ExcludeFromAdminBundle
                    && definition.EffectiveAllowedActorTypes.Contains(UserActorType.TenantAdmin)
                )
                .Select(definition => definition.Code)
                .Concat(TenantAdminCommunicationExtras)
                .Distinct()
                .ToArray(),
            Role.SystemEmployee =>
            [
                CustomersView,
                CustomersManage,
                CloudStorageFileView,
                CloudStorageFileUpload,
                CloudStorageFileDownload,
                CloudStorageLibraryView,
                // Organizar archivos en carpetas es trabajo operativo diario, no
                // administrativo — a diferencia de recyclebin.manage/settings/audit.
                CloudStorageFolderManage,
                // Compartir/revocar un archivo puntual es trabajo operativo; otorgar
                // Upload/EditMetadata en un link o tocar su expiracion queda en
                // share.manage, reservado a TenantAdmin (ver PermissionDefinition).
                CloudStorageShareCreate,
                CloudStorageShareRevoke,
                // Signature: el empleado prepara solicitudes y consulta resultados. Cancelar entra:
                // quien la mandó es quien se da cuenta de que salió mal, y el ownership del handler
                // ya lo limita a las suyas. Fuera quedan settings, reservados a TenantAdmin.
                SignatureRequestCreate,
                SignatureRequestRead,
                SignatureRequestResend,
                // Extender el vencimiento ya lo venía haciendo el empleado: el endpoint pedía resend.
                // Al darle su permiso propio se explicita quién puede, sin quitárselo a nadie.
                SignatureRequestExpire,
                SignatureRequestCancel,
                // Su propia firma persistente. Antes bastaba con request.create, así que todo preparador
                // ya la administraba; sin esto, "My Signature" dejaría de funcionar para el empleado.
                SignaturePreparerManage,
                // F4 — Antes la "firma propia" solo dependía del kill-switch AllowEmployeeOwnSignature;
                // ahora además se gatea por este permiso. Sembrado para TODOS los empleados (transición
                // segura: nadie pierde capacidad al desplegar; el admin lo quita cuando quiera).
                SignatureSignOwn,
                SignatureDocumentPrepare,
                SignatureDocumentSign,
                // view/download salen del bundle al quedar reservados: no gatean nada (ver documento es
                // request.read y el sellado se descarga con cloudstorage.file.download), y un reservado
                // no puede venir concedido de fábrica.
                SignatureDocumentSend,
                // Communication: mismo set que sembró la migración AddCommunicationPermissions
                // para el rol "Employee" — nunca host de settings/analytics/moderate/record.
                CommunicationChatStart,
                CommunicationChatReply,
                // Armar un grupo con dos colegas para coordinar un caso es trabajo diario; quedan
                // fuera moderate y group.manage_members, que son gobernanza del chat.
                CommunicationGroupCreate,
                CommunicationSupportOpen,
                CommunicationCallStart,
                CommunicationVideoCallStart,
                CommunicationMeetingCreate,
                CommunicationMeetingJoin,
                CommunicationMeetingHost,
                CommunicationScreenshotCreate,
                CommunicationNotificationRead,
                // Correspondence: el empleado ve el inbox filtrado por customer de su tenant,
                // puede descargar los adjuntos que aparecen ahí, redactar/responder
                // correspondencia (Fase 11), y enviarla (Fase 14) — mismo criterio operativo que
                // ya cubre el resto de estos permisos, no reservado a TenantAdmin.
                CorrespondenceRead,
                CorrespondenceAttachmentDownload,
                CorrespondenceCompose,
                CorrespondenceReply,
                CorrespondenceSend,
                // Connectors: el empleado puede ver qué cuentas de correo están conectadas (para
                // elegir remitente al redactar correspondencia, o diagnosticar por qué algo no
                // llegó) — no incluye accounts.write (conectar/desconectar el buzón de OFICINA
                // compartido es una acción de configuración reservada a TenantAdmin por defecto,
                // mismo criterio que CloudStorageSettingsManage/SignatureSettingsManage).
                ConnectorsAccountsRead,
                // connect_own: conectar/administrar su propio buzón personal. ON por defecto; el admin
                // lo restringe por usuario desde Edit access.
                ConnectorsAccountsConnectOwn,
                // office.read: ver el buzón de oficina y su correo. ON por defecto; deny per-usuario
                // para dejar al empleado solo con su personal.
                ConnectorsAccountsOfficeRead,
                // Scribe: el empleado puede ver los templates/layouts/event-mappings vigentes
                // (System y del tenant) para redactar/diagnosticar comunicaciones — mismo criterio
                // operativo que ConnectorsAccountsRead. No incluye templates.write/layouts.write/
                // event_mappings.write (crear o publicar una versión es un cambio de configuración
                // reservado a TenantAdmin por defecto, mismo criterio que ConnectorsAccountsWrite/
                // CloudStorageSettingsManage/SignatureSettingsManage), ni campaigns.read/write (sin
                // controller real todavía, ver PermissionDefinition), ni scribe.render (M2M-only,
                // nunca un permiso humano — ver PermissionDefinition).
                ScribeTemplatesRead,
                ScribeEventMappingsRead,
                // Postmaster: el empleado puede ver el historial de envíos y la suppression list
                // (diagnosticar por qué un correo no llegó) — no incluye providers.write ni
                // suppression.write (configurar el proveedor de correo del tenant o dar de baja
                // una supresión es una acción de configuración, reservada a TenantAdmin por
                // defecto, mismo criterio que ConnectorsAccountsWrite/CloudStorageSettingsManage).
                PostmasterMessagesRead,
                PostmasterSuppressionRead,
                PostmasterProvidersRead,
                // Notification: el empleado consulta templates/layouts vigentes y el historial de
                // envíos para diagnosticar — no incluye template.manage/layout.manage/
                // settings.manage (cambios de configuración, reservados a TenantAdmin) ni
                // campaign.view/manage (sin controller real todavía, ver PermissionDefinition).
                NotificationEmailView,
                NotificationTemplateView,
                // PaymentApp/PaymentClient: el empleado consulta pagos/config/links/payouts/
                // recurrentes del propio tenant para atender consultas de clientes — no incluye
                // refund/charge/manage/onboard (mover dinero o cambiar configuración de cobro es
                // una acción reservada a TenantAdmin por defecto, mismo criterio que
                // ConnectorsAccountsWrite/CloudStorageSettingsManage) ni admin.cross_tenant
                // (PlatformOnly, ni siquiera TenantAdmin lo recibe).
                PaymentAppSaaSPaymentRead,
                PaymentAppProviderCustomerRead,
                PaymentClientConfigRead,
                PaymentClientPaymentRead,
                PaymentClientPaymentLinkRead,
                PaymentClientConnectAccountRead,
                PaymentClientPayoutRead,
                PaymentClientRecurringRead,
                // Reminder sí entra en el bundle por defecto del empleado, a diferencia de Notes:
                // un recordatorio es del propio usuario (Reminder.UserId), no un recurso compartido
                // del tenant. Sin estos dos permisos un empleado no podría ni crearse un
                // recordatorio propio — el servicio le quedaría inservible.
                RemindersRead,
                RemindersWrite,
                // Task: los tres operativos entran en el bundle del empleado. Assign también, y no
                // es una concesión: el flujo estrella del servicio es «preparar → revisión interna»,
                // donde el preparador le pasa la tarea al revisor. Sin tasks.assign por defecto ese
                // flujo no existe el día uno (§2.2 del modelo). Quedan fuera manage_all (override de
                // supervisión, por rol explícito) y templates.manage (configuración de la firma,
                // reservada a TenantAdmin — mismo criterio que ScribeTemplatesWrite).
                TasksRead,
                TasksWrite,
                TasksAssign,
                // Quien pide el documento es quien cierra lo que llega: separarlo obligaria a que
                // otra persona valide cada W-2, que no es como trabaja una firma.
                TasksClientRequestsManage,
                FormTemplatesRead,
                FormTemplatesManage,
                FormTemplatesPublish,
                FormRequestsManage,
                // Ver, revisar y enviar a externos es el trabajo diario del preparador; revelar el SSN,
                // los enlaces públicos y los avisos de consentimiento quedan para el admin.
                FormRequestsRead,
                FormRequestsReview,
                FormRequestsSendExternal,
                // El preparador agenda con sus clientes y bloquea su propia agenda. Fuera quedan
                // manage_all y types.manage: configuracion de la firma.
                CalendarRead,
                CalendarWrite,
                // Catalog (productos/servicios), Inventory y SMS son trabajo operativo diario de la firma
                // (facturar servicios, ajustar stock, avisar por SMS), no configuración administrativa —
                // mismo criterio que Reminders/Tasks/Calendar. Estaban en el catálogo (el TenantAdmin los
                // recibe por el filtro), pero nunca se agregaron a este bundle explícito, así que el
                // empleado recibía 403 en esas secciones. Son transversales (sin módulo): siempre efectivos.
                CatalogRead,
                CatalogWrite,
                CatalogDelete,
                InventoryRead,
                InventoryWrite,
                InventoryAdjust,
                SmsSend,
                SmsRead,
                // Facturación tenant→cliente (Invoices + IssuerProfile). Operativo diario del preparador,
                // no billing de suscripción (eso es billing.*, peligroso/admin-only, aparte a propósito).
                InvoicingView,
                InvoicingManage,
                // Campaigns: el preparador arma y manda las campañas de su firma. Fuera queda
                // senders.manage (la identidad del remitente de la oficina es configuración).
                // El módulo "campaigns" es de plan Pro: el gate de módulo lo filtra por plan.
                CampaignsView,
                CampaignsManage,
                CampaignsSend,
                // Financial Insights: el preparador importa y revisa los extractos de sus clientes.
                // El módulo "financial_insights" lo filtra el gate por plan o add-on.
                FinancialImport,
                FinancialView,
                // Mileage: el preparador revisa los viajes de sus clientes asignados. El módulo lo filtra el gate.
                MileageView,
                // Notes: una nota es del propio autor (el handler lo impone con
                // CreatedByUserId == actorUserId), igual que un recordatorio. Sin estos dos el
                // empleado no podía ni escribirse una nota sobre el caso que está preparando — el
                // servicio le quedaba inservible. Fuera queda notes.view_all, que es gobernanza.
                NotesRead,
                NotesManage,
                // Referidos y Wallet NO vienen de fábrica en el empleado: el código de la oficina, sus premios y el
                // saldo son del negocio. El owner decide quién los ve dándole un rol con referrals.own.read /
                // referrals.reward.read / wallet.view. Lo mismo los totales de facturación (invoicing.summary.view).
            ],
            Role.SystemCustomerPortal =>
            [
                PortalFoldersView,
                TasksPortalClientRequests,
                CalendarPortalRead,
                CalendarPortalBook,
                PortalForms,
                // El cliente lee las notas que su preparador marcó ClientVisible (PortalNotesController,
                // GET /notes/portal). Faltaba en el bundle del rol → el Portal recibía 403 aunque no
                // hubiera notas. `notes.manage`/`notes.read` son del staff; PortalRead es exclusivo del cliente.
                NotesPortalRead,
                CloudStorageFileView,
                CloudStorageFileUpload,
                FinancialPortalImport,
                MobileTripsRead,
                MobileTripsManage,
                MobileTripsSync,
                MobileConfigurationRead,
                MobileVehiclesRead,
                MobileVehiclesManage,
                CloudStorageFileDownload,
                // Communication: mismo set que sembró la migración AddCommunicationPermissions
                // para el rol "Customer Portal" — nunca moderate/host/record/settings.
                CommunicationChatStart,
                CommunicationChatReply,
                CommunicationSupportOpen,
                // El cliente puede INICIAR llamada/videollamada 1:1 a su preparador desde el chat del
                // portal (antes solo podía recibir).
                CommunicationCallStart,
                CommunicationVideoCallStart,
                // portal.calls.use es la palanca que el administrador ve en el cajón de accesos del
                // cliente ("quitarle las llamadas a este cliente"). Va al bundle ANTES de que las
                // rutas la exijan: sin esto, aplicarla dejaría sin llamadas a todos los clientes
                // que ya existen.
                PortalCallsUse,
                CommunicationMeetingJoin,
                CommunicationScreenshotCreate,
                CommunicationNotificationRead,
            ],
            _ => [],
        };

    /// <summary>
    /// 2026-08-06 (hallazgo real, encontrado verificando self-healing de RolePermissionsProjections
    /// en Notes) — permisos con los que se siembra/reconcilia el rol de sistema TenantAdmin de CADA
    /// tenant (<see cref="RoleRepository.EnsureSystemRolesAsync"/> al crear el tenant,
    /// <c>SystemRolePermissionsSyncService</c> para reconciliar tenants existentes cuando el
    /// catálogo cambia). A diferencia de <see cref="SystemRoleDefaults"/>/<see cref="DefaultsFor"/>
    /// (que SÍ excluyen <see cref="Permission.IsDangerous"/> — correcto para el bundle sugerido al
    /// crear un rol CUSTOM vía <see cref="RolePermissionGuard"/>, donde un TenantAdmin no debe poder
    /// otorgar auto-escalada/billing/legal a un rol de staff sin decisión explícita), este método
    /// SÍ incluye <c>IsDangerous</c>: el rol de sistema TenantAdmin representa al dueño/admin raíz
    /// del propio tenant, y el propio catálogo documenta caso por caso que roles.manage/billing.*/
    /// subscription.manage/tenant_domains.manage/cloudstorage.legal.manage "SÍ tienen un caso de uso
    /// legítimo para un TenantAdmin" — la exclusión de IsDangerous nunca tuvo un mecanismo real de
    /// "asignación explícita" para llegar a ese rol de sistema, dejando a TODO tenant sin nadie
    /// capaz de gestionar roles/billing/dominios/legal-hold desde que existe el tenant. Sigue
    /// excluyendo PlatformOnly e IsCustomerPortal, igual que <see cref="SystemRoleDefaults"/>.
    /// </summary>
    public static IReadOnlyCollection<string> SystemTenantAdminRootPermissions() =>
        All.Where(definition =>
                definition.EffectiveAllowedActorTypes.Contains(UserActorType.TenantAdmin)
                && !definition.IsReserved
                // D1 — también se excluye del set que recibe el rol de sistema del TenantAdmin
                // raíz. El owner no NECESITA la suscripción (le llegan las alertas por
                // TenantOwnerAudience); dejarla fuera del bundle evita que al crear un segundo
                // TenantAdmin herede el "spam" automáticamente.
                && !definition.ExcludeFromAdminBundle
            )
            .Select(definition => definition.Code)
            .ToArray();

    /// <summary>
    /// Permisos efectivos de respaldo cuando un usuario aún no tiene roles asignados
    /// (usuarios creados antes del modelo RBAC).
    /// </summary>
    public static IReadOnlyCollection<string> DefaultsFor(UserActorType actorType) =>
        actorType switch
        {
            UserActorType.TenantAdmin or UserActorType.PlatformAdmin => SystemRoleDefaults(Role.SystemTenantAdmin),
            UserActorType.TenantEmployee => SystemRoleDefaults(Role.SystemEmployee),
            UserActorType.CustomerPortal => SystemRoleDefaults(Role.SystemCustomerPortal),
            _ => [],
        };
}
