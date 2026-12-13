using BuildingBlocks.Results;
using Microsoft.AspNetCore.Http;

namespace BuildingBlocks.Web.Results;

public static class ErrorHttpMapping
{
    public static int ToHttpStatusCode(this Error error) =>
        error.Code switch
        {
            "Trip.SequenceConflict"
            or "Trip.ReplayConflict"
            or "Trip.StateConflict"
            or "Vehicle.InUse"
            or "MileageRate.InForceConflict"
            or "StandardMileageRate.AlreadyPublishedConflict"
            or "StandardMileageRate.StateConflict" => StatusCodes.Status409Conflict,
            "Trip.NotFound"
            or "Vehicle.NotFound"
            or "MileageRate.NotFound"
            or "StandardMileageRate.NotFound"
            or "Tenant.NotFound"
            or "Invitation.NotFound"
            or "User.NotFound"
            or "Role.NotFound"
            or "Session.NotFound"
            or "Permission.NotFound"
            or "Mfa.DeviceNotFound"
            or "File.NotFound"
            or "Folder.NotFound"
            or "EmailConfiguration.NotFound"
            or "EmailTemplate.NotFound"
            or "EmailLayout.NotFound"
            or "EmailTemplateVersion.NotFound"
            or "EmailLayoutVersion.NotFound"
            or "EmailTemplate.VersionNotFound"
            or "EmailLayout.VersionNotFound"
            or "EmailRenderer.NoMapping"
            or "EmailRenderer.NoPublishedVersion"
            or "EmailRenderer.LayoutVersionNotFound"
            or "Campaign.NotFound"
            or "EmailAccount.NotFound"
            or "EmailMessage.NotFound"
            or "TenantDomain.NotFound"
            or "ShareLink.NotFound"
            // Restaurar por un folderId que no es una raíz de papelera válida → 404 (como un NotFound).
            or "Folder.NotDeleted"
            or "TenantEmailAccount.NotFound"
            or "TenantEmailAccount.NotFound"
            or "ProviderWatchSubscription.NotFound"
            or "GetMessageAttachmentHandler.AttachmentNotFound"
            or "IncomingEmail.NotFound"
            or "IncomingEmailAttachment.NotFound"
            or "EmailThread.NotFound"
            or "Draft.NotFound"
            or "EventTemplateMapping.NotFound"
            or "Tenant.Logo.NotFound"
            // Fase 16.5 (hardening Postmaster): los 4 códigos NotFound propios de Postmaster no
            // tenían entrada explícita y caían al default (400) en vez del 404 semánticamente
            // correcto — mismo gap exacto que EventTemplateMapping.NotFound tuvo en Scribe Fase 10.5.
            or "SentMessage.NotFound"
            or "TenantEmailProvider.NotFound"
            or "SystemEmailProvider.NotFound"
            or "SuppressionListEntry.NotFound"
            or "SaaSPayment.NotFound"
            or "TenantProviderCustomer.NotFound"
            or "TenantProviderCustomer.MethodNotFound"
            or "TenantPaymentConfig.NotFound"
            or "TenantPayment.NotFound"
            or "PaymentLink.NotFound"
            or "TenantConnectAccount.NotFound"
            or "PayoutSchedule.NotFound"
            or "TenantRecurringPayment.NotFound"
            or "TenantRecurringPayment.ScheduleNotFound"
            or "TermsVersion.NotFound"
            or "Onboarding.TokenReferenceNotFound"
            or "Onboarding.NotFound"
            or "Onboarding.ChallengeNotFound"
            or "Onboarding.ReceiptNotFound"
            // Notes Fase 7 (hardening post-Fase-6): Note.NotFound/AttachmentNotFound no tenían
            // entrada explícita y caían al default (400) en vez del 404 semánticamente correcto —
            // mismo gap exacto que EventTemplateMapping.NotFound tuvo en Scribe Fase 10.5.
            or "Note.NotFound"
            or "Note.AttachmentNotFound"
            // Reminder Fase 6 — también es la respuesta a un recordatorio ajeno: no hay
            // Reminder.NotOwner, porque un 403 confirmaría que ese id existe en el tenant.
            or "Reminder.NotFound"
            or "Task.NotFound"
            or "Task.Dependency.NotFound"
            or "Task.Timer.NotFound"
            or "Task.Label.NotFound"
            or "Task.Attachment.NotFound"
            or "Task.Template.NotFound"
            or "Task.Status.NotFound"
            or "FormTemplate.NotFound"
            or "FormTemplateVersion.NotFound"
            or "FormRequest.NotFound"
            or "FormAttachment.NotFound"
            or "FormRequest.AttachmentNotFound"
            or "FormSensitiveAnswer.NotFound"
            or "FormLibrary.NotFound"
            or "FormActionRun.NotFound"
            or "FormParticipant.NotFound"
            or "ConsentNotice.NotFound"
            or "ConsentNotice.VersionNotFound"
            or "Calendar.Appointment.NotFound"
            or "Calendar.Type.NotFound"
            or "Calendar.Availability.NotFound"
            or "Calendar.Availability.BlockNotFound"
            or "Calendar.Exception.NotFound"
            // El pedido de otro cliente responde igual que uno inexistente: distinguirlos le
            // confirmaria al cliente que ese pedido existe.
            or "ClientRequest.NotFound"
            or "ClientRequest.TaskNotFound"
            // Opción B (recuperación pull de permisos, endpoint interno de Auth) — el status exacto
            // no cambia el comportamiento del caller M2M (IPermissionsSnapshotClient trata cualquier
            // no-2xx igual, devuelve null), pero se mapea explícito de todos modos por consistencia
            // con el resto del catálogo.
            or "Auth.UserNotFound"
            or "catalog.itemNotFound"
            or "catalog.categoryNotFound"
            or "inventory.stockLevelNotFound"
            or "inventory.supplierNotFound"
            or "inventory.itemSupplierNotFound"
            or "Signature.Profile.NotFound"
            or "Signature.Profile.NoEffective"
            // Tenant todavía no sembró la marca de la plataforma (el seeder corre al arrancar).
            or "PlatformSettings.NotFound"
            // La fila única de la política de moderación (T-20) la siembra la migración.
            or "ContentModeration.PolicyMissing"
            or "PrivacyRequest.NotFound"
            or "Customer.Erasure.NotFound" => StatusCodes.Status404NotFound,
            "TenantDomain.SlugLength"
            or "TenantDomain.SlugInvalid"
            or "TenantDomain.SlugReserved"
            or "TenantDomain.Tenant"
            or "TenantDomain.BaseDomain"
            or "TenantDomain.HostInvalid"
            or "TenantDomain.NotCustomHostname"
            or "TenantDomain.NotSubdomain"
            or "TenantDomain.SlugUnchanged"
            or "TenantDomain.InvalidTransition"
            or "TenantDomain.ReservationEmail"
            or "TenantDomain.ReservationTtl"
            or "Auth.TenantIdRequired"
            // EventTemplateMapping.{Tenant,TenantRequired,TenantNotAllowed} son validación de
            // contexto de tenant (falta contexto / contexto no permitido para el Scope), no un
            // problema de autorización — mismo tratamiento que sus equivalentes EmailTemplate.*/
            // EmailLayout.* (Tenant/TenantRequired/TenantNotAllowed), que tampoco están mapeados
            // explícitamente en este archivo y por eso ya caen correctamente en el "default" 400
            // de más abajo. Se agregan acá explícitos (mismo resultado, 400) en vez de dejarlos
            // caer al default, para que los 5 códigos de EventTemplateMapping quedan documentados
            // 1:1 en este mapping — a diferencia de NotFound/Forbidden, NO se mapean a 403: hacerlo
            // sería una regresión real de semántica HTTP (error de validación de payload, no de
            // autorización) y una desviación del comportamiento ya establecido para sus
            // equivalentes de Templates/Layouts.
            or "EventTemplateMapping.Tenant"
            or "EventTemplateMapping.TenantRequired"
            or "EventTemplateMapping.TenantNotAllowed"
            // 8.1 — validación de los guardrails del link-only share al crearlo (falta password que la
            // oficina exige / expiración por encima del máximo permitido): 400, no autorización.
            or "ShareLink.PasswordRequiredForLinkShare"
            or "ShareLink.ShareLifetimeExceedsMax"
            // Client Forms: texto del staff con un identificador fiscal o de tarjeta, y prellenado aún no disponible.
            or "FormRequest.TextContainsSensitiveData"
            or "FormRequest.PrefillNotAvailable"
            or "FormCatalogUsage.InvalidTargetKey" => StatusCodes.Status400BadRequest,
            "TenantDomain.ReservationConsumed"
            or "TenantDomain.ReservationExpired"
            or "TenantDomain.HostTaken"
            or "TenantDomain.SlugTaken"
            or "TenantDomain.SlugReservedTemporarily"
            or "TenantDomain.NotReadyForActivation"
            or "TenantEmailAccount.InvalidTransition"
            or "IncomingEmailAttachment.InvalidTransition"
            or "IncomingEmailAttachment.NotReady"
            or "IncomingEmail.NotTrashed"
            or "Draft.NotTrashed"
            or "Draft.InvalidTransition"
            or "catalog.duplicateSku"
            or "catalog.categoryHasChildren"
            or "inventory.insufficientStock"
            // Solapamiento que el tipo de cita declara como error. El aviso, en cambio, sale en un 201.
            or "Calendar.Appointment.Conflict"
            or "Calendar.Appointment.DailyCapReached"
            or "Calendar.Exception.Duplicate"
            // El alta y la edicion de un cliente: ya hay uno igual en el tenant.
            or "Customer.DuplicateFound"
            or "Customer.EmailAlreadyInUse"
            // Ya hay una compra de asientos esperando pago: abrir otra arriesga cobrar dos veces.
            or "Seat.CheckoutInProgress"
            // El plan ya trae ese add-on, o el tenant ya lo tiene activo.
            or "AddOn.AlreadyIncludedInPlan"
            or "AddOn.AlreadyActive"
            or "AddOn.CancelStorageNeedsConfirmation"
            // Resetear el segundo factor de un cliente que aún no tiene acceso al portal.
            or "Auth.NoPortalAccount"
            or "Session.CurrentSessionNotRevocable"
            or "Session.SelfRevokeNotAllowed"
            // PB-11: PDF firmado en plazo o en legal hold; todavía no se puede borrar.
            or "File.SignatureRetention"
            or "File.SignatureLegalHold"
            // PB-07: "Delete client" bloqueado (§6107 o legal hold), ya hecho o solicitud cerrada.
            or "Customer.Erasure.Blocked"
            or "Customer.Erasure.AlreadyErased"
            or "Customer.Erasure.AlreadyCompleted"
            or "PrivacyRequest.Closed"
            or "PrivacyRequest.NotErasure"
            or "PrivacyRequest.CustomerMismatch" => StatusCodes.Status409Conflict,
            "FormTemplate.Archived"
            or "FormTemplate.NotArchived"
            or "FormTemplate.NothingToPublish"
            or "FormTemplate.HasPublishedVersions"
            or "FormTemplate.ConcurrencyConflict"
            or "FormRequest.InvalidTransition"
            or "FormRequest.NotEditable"
            or "FormRequest.AlreadyOpenForTemplate"
            or "FormRequest.AttachmentsNotReady"
            or "FormRequest.ReminderLimitReached"
            or "FormRequest.ConcurrencyConflict"
            or "FormRequest.ProfileUpdateAlreadyApproved"
            or "FormRequest.CustomerUnavailable"
            or "FormRequest.TemplateNotPublished"
            or "FormRequest.AttachmentAlreadyRegistered"
            or "FormRequest.NoAccessLink"
            or "FormRequest.ResendNotAllowed"
            // Acciones posteriores al envío: reintento no admitido o vínculo todavía en conflicto.
            or "FormActionRun.NotRetryable"
            or "FormActionRun.NotAvailable"
            or "FormRequest.CustomerHasOpenRequest"
            or "FormRequest.LinkNotBlocked"
            // Externos: el email ya es de un cliente, el prospecto ya es cliente, o la misma persona ya envió el enlace.
            or "FormParticipant.EmailBelongsToCustomer"
            or "FormParticipant.AlreadyConverted"
            or "PublicForm.AlreadySubmitted"
            // Biblioteca TaxVision: revisar una versión que no es la última publicada, o listar/revisar una
            // plantilla sin versión publicada — conflicto de estado, no de forma.
            or "FormLibrary.ReviewVersionMismatch"
            or "FormLibrary.NotPublished"
            // Descuento de la suscripción: ya hay uno vigente, o no hay ninguno para terminar.
            or "Subscription.Discount.AlreadyActive"
            or "Subscription.Discount.NotActive" => StatusCodes.Status409Conflict,
            "ConsentNotice.Archived"
            or "ConsentNotice.KeyTaken"
            or "ConsentNotice.ConcurrencyConflict"
            or "FormConsentRecord.AlreadyAccepted"
            or "answer.consent_required_before_collection" => StatusCodes.Status409Conflict,
            "TenantDomain.Disabled"
            or "TenantDomain.PrimaryCannotBeDisabled"
            or "SetupWatchHandler.Forbidden"
            or "GetMessageBodyHandler.Forbidden"
            or "GetMessageAttachmentHandler.Forbidden"
            or "SendMessageHandler.Forbidden"
            or "SendMessageHandler.PermissionDenied"
            or "SendCorrespondenceMessageHandler.AccountNotFound" => StatusCodes.Status403Forbidden,
            "TenantDomain.CloudflareHttp"
            or "TenantDomain.CloudflareRejected"
            or "SetupWatchHandler.ProviderFailed"
            or "WatchRenewalService.RenewalFailed"
            or "WatchRenewalService.SubscriptionExpired"
            or "GetMessageBodyHandler.ProviderFailed"
            or "GetMessageAttachmentHandler.ProviderFailed"
            or "SendMessageHandler.TransientProviderError"
            or "SendCorrespondenceMessageHandler.ConnectorsSendFailed"
            or "SendCorrespondenceMessageHandler.AttachmentFetchFailed"
            or "ConnectorsClient.EmptyResponse"
            or "ConnectorsClient.UnexpectedStatus"
            or "CloudStorageClient.EmptyResponse"
            or "CloudStorageClient.UnexpectedStatus"
            or "CloudStorageClient.FileNotRegistered"
            or "CorrespondenceTempBucketUploader.UploadFailed"
            or "PostmasterClient.EmptyResponse"
            or "PostmasterClient.UnexpectedStatus"
            or "PaymentAppClient.EmptyResponse"
            or "PaymentAppClient.UnexpectedStatus"
            or "Tenant.Logo.Storage.Upload"
            or "Tenant.Logo.Storage.Download"
            or "Tenant.Logo.Storage.Delete"
            or "Onboarding.TermsContentFetchFailed"
            or "Stripe.CheckoutSession.Failed"
            or "Stripe.CheckoutSession.MissingPaymentIntent"
            or "PayPal.AuthenticationFailed"
            or "PayPal.AuthenticationEmptyResponse"
            or "PayPal.CheckoutSession.Failed"
            or "PayPal.CheckoutSession.EmptyResponse"
            or "PayPal.CheckoutSession.MissingApprovalLink"
            or "PayPal.WebhookSignature.VerificationFailed"
            or "PayPal.WebhookSignature.EmptyResponse"
            or "Manual.CheckoutSession.NotSupported"
            or "Intellipay.CheckoutSession.NotImplemented" => StatusCodes.Status502BadGateway,
            "ConnectorsClient.ServiceAuthUnavailable"
            or "ConnectorsClient.Unavailable"
            or "ConnectorsClient.RequestFailed"
            or "CloudStorageClient.ServiceAuthUnavailable"
            or "CloudStorageClient.RequestFailed"
            or "Draft.AttachmentUnverifiable"
            or "PostmasterClient.ServiceAuthUnavailable"
            or "PostmasterClient.RequestFailed"
            or "PaymentAppClient.RequestFailed"
            or "Tenant.Logo.Storage.Auth"
            // Auth no pudo subir la foto de perfil al bucket temporal: transitorio, se reintenta.
            or "User.AvatarStorageUnavailable"
            // Customer no pudo pedirle a Auth la invitación al portal: transitorio, se reintenta.
            or "Customer.PortalAccessUnavailable"
            // MinIO no aceptó la foto del cliente: transitorio, se reintenta.
            or "Customer.Avatar.StorageUnavailable"
            or "Customer.Erasure.ChecksUnavailable" => StatusCodes.Status503ServiceUnavailable,
            "GetMessageBodyHandler.Timeout" or "GetMessageAttachmentHandler.Timeout" or "SendMessageHandler.Timeout" =>
                StatusCodes.Status504GatewayTimeout,
            "GetMessageBodyHandler.RateLimited"
            or "GetMessageAttachmentHandler.RateLimited"
            or "SendMessageHandler.RateLimited"
            or "SendMessageHandler.QuotaExceeded" => StatusCodes.Status429TooManyRequests,
            "SendMessageHandler.AuthExpired" => StatusCodes.Status401Unauthorized,
            "Auth.Invalid"
            or "Auth.InvalidInvitation"
            or "Auth.InvalidRefreshToken"
            or "Auth.InvalidResetToken"
            or "Auth.InvalidVerificationToken"
            or "Auth.InvalidVerificationCode"
            or "Auth.MfaInvalid"
            or "Auth.SessionRevoked"
            // El vale de handoff del login central es la credencial portadora del canje; uno
            // inválido/vencido/ya usado es un fallo de autenticación (401), igual que el refresh token.
            or "Auth.HandoffInvalid"
            // El vale de takeover de sesión única es igual: portador, un solo uso; uno inválido es 401.
            or "Auth.TakeoverInvalid"
            // Step-up vencido o ausente (RFC 9470): 401 para que el cliente pida la contraseña y reintente.
            or "Auth.ReauthenticationRequired"
            or "Onboarding.SessionRequired"
            or "Onboarding.SessionInvalid"
            or "Onboarding.SessionExpired"
            or "Auth.InvalidClient" => StatusCodes.Status401Unauthorized,
            "Auth.Inactive"
            or "Tenant.Inactive"
            or "TenantPaymentConfig.NotActive"
            or "Invitation.Forbidden"
            // SP-16: roles y permisos del dueño de la oficina.
            or "User.OwnerProtected"
            // Reanudar un agendado de Campaigns exige poder enviar campañas (lo toma a su nombre).
            or "CampaignSchedule.ResumeTakeoverNotAllowed"
            or "Session.Forbidden"
            or "Mfa.RequiredByPolicy"
            or "Auth.StepUpRequired"
            // Account del Landing: token de otra superficie, actor no admin, origen no permitido o MFA pendiente.
            or "Auth.SurfaceNotAllowed"
            or "Auth.AccountAdminOnly"
            or "Auth.OriginNotAllowed"
            or "Auth.AccountMfaSetupRequired"
            or "SeatSlots.CrossTenant"
            or "SeatSlots.AdminRequired"
            or "Subscription.Suspended"
            // Expiración/Dunning (Fase 2): acceso cortado porque la suscripción de la oficina cayó en
            // lapso. Es un bloqueo de autorización (como Tenant.Inactive/Subscription.Suspended), no un
            // 400 genérico — el front lo detecta por el code para mostrar la pantalla de renovación.
            or "Auth.SubscriptionInactive"
            // Acceso comercial por aplicación: la oficina no tiene la aplicación o el token es de otra.
            or "Auth.ApplicationAccessNotIncluded"
            or "Auth.ClientApplicationsNotIncluded"
            or "Mobile.ApplicationAccessNotIncluded"
            or "Authz.ApplicationNotAllowed"
            or "StorageQuota.Suspended"
            // La oficina no tiene la feature: es del plan, no un payload inválido.
            or "Entitlement.FeatureUnavailable"
            or "File.NotAvailable"
            or "IncomingEmailAttachment.Blocked"
            // T-20: retenido por la moderación de contenido; no es "todavía no" (409) sino "no se ofrece".
            or "IncomingEmailAttachment.UnderReview"
            or "File.Forbidden"
            // Carpeta reservada a servicios (Avatars): un usuario no sube ahí directo.
            or "File.FolderReserved"
            // Foto de perfil: el cliente del portal la maneja en su ficha de Customer, no en Auth.
            or "User.AvatarNotAllowed"
            or "Folder.Forbidden"
            // Carpetas de sistema (prefijo sys.*): el aggregate y los handlers rechazan fail-closed
            // Rename/Move/Delete sobre ellas. 403, no 400: es denegacion por regla de dominio.
            or "Folder.SystemProtected"
            // A1 — borrar una carpeta con contenido exige el permiso de borrar archivos.
            or "Folder.FileDeletePermissionRequired"
            or "EmailConfiguration.Forbidden"
            or "EmailTemplate.Forbidden"
            or "EmailLayout.Forbidden"
            or "EventTemplateMapping.Forbidden"
            // SCR-SEC-01 (Scribe): correo de plataforma que una oficina no puede sustituir ni remapear.
            or "EmailTemplate.KeyNotOverridable"
            or "EventTemplateMapping.TenantMappingsNotAllowed"
            or "Campaign.Forbidden"
            or "EmailAccount.Forbidden"
            or "Role.PermissionNotAssignable"
            or "Role.NotAssignableToCustomerPortal"
            or "ShareLink.Forbidden"
            or "ShareLink.PublicSharingDisabled"
            // 8.1 — la oficina apagó el link-only sharing: bloqueo de política de tenant, igual que
            // PublicSharingDisabled (403), no un 400 de payload.
            or "ShareLink.LinkSharingDisabled"
            or "ShareLink.ElevatedPermissionRequiresManage"
            or "Note.Forbidden"
            or "Task.Forbidden"
            or "Task.Reference.CustomerNotVisible"
            // CN-01/CN-03: archivo o cliente que el empleado no ve.
            or "Draft.AttachmentNotAccessible"
            or "Draft.CustomerNotVisible"
            // PC-05: legal hold de otro origen.
            or "File.LegalHoldNotYours"
            or "ClientRequest.CustomerNotVisible"
            // Sin configure_actions se edita el formulario pero no su mapeo de datos ni sus acciones.
            or "FormTemplate.ConfigureActionsRequired"
            // Aplicar datos fiscales al perfil (filing status, SSN) exige actor admin.
            or "FormRequest.ProfileUpdateForbidden"
            or "Task.Timer.NotOwner"
            or "Task.Time.NotOwner"
            or "Auth.UserInactive"
            or "Onboarding.SessionEmailMismatch"
            or "Onboarding.SessionChallengeMismatch"
            or "Onboarding.SessionOnboardingMismatch"
            or "Onboarding.PayerEmailMismatch"
            // A1 — firmar como preparer con el PTIN/EFIN de otro no es un error de forma, es una
            // denegación: el que firma tiene que ser el preparer asignado a la solicitud.
            or "Signature.Request.PreparerNotSelf"
            or "SignatureRequest.NotOwner"
            or "Signature.Profile.Forbidden"
            or "Signature.Profile.NotVisible"
            or "Signature.Profile.OwnSignatureDisabled"
            or "Signature.Document.VerificationRequired"
            // Portal del cliente: regla deny per-item (Fase 4). El code es estable para que el UI lo mapee.
            or "cloudstorage.customer_access.denied"
            // Solo el tenant de plataforma administra la biblioteca de formularios.
            or "FormLibrary.PlatformOnly" => StatusCodes.Status403Forbidden,
            "Tenant.SubdomainConflict"
            or "User.EmailConflict"
            or "Invitation.PendingConflict"
            // Acceso al portal: el email ya es de la cuenta de portal de otro cliente, o el acceso de este
            // cliente está desactivado (se reactiva, no se reinvita).
            or "Auth.PortalEmailInUse"
            or "Auth.PortalAccessDeactivated"
            or "Role.NameConflict"
            or "Plan.UserLimitReached"
            or "Plan.InvitationLimitReached"
            or "Mfa.AlreadyEnabled"
            or "StorageQuota.Exceeded"
            or "StorageQuota.InsufficientForOperation"
            // Lo mismo, como lo ve un cliente de la oficina.
            or "Storage.TemporarilyUnavailable"
            // Aprobar/rechazar/reportar un archivo que ya no está en revisión ni bloqueado por contenido.
            or "ContentModeration.NotUnderModeration"
            or "EmailConfiguration.Conflict"
            or "EmailTemplate.KeyConflict"
            or "EmailLayout.NameConflict"
            or "EmailAccount.Conflict"
            or "ShareLink.AlreadyRevoked"
            or "TenantPaymentConfig.AlreadyExists"
            // Borrar un proveedor con pagos dejaría sin verificar sus reembolsos/disputas: se desactiva.
            or "TenantPaymentConfig.HasPayments"
            // 2026-07-20 — DeleteFolderHandler: la carpeta tiene subfolders o archivos directos,
            // el llamador debe vaciarla primero. Sin esta entrada caía al default 400.
            or "Folder.NotEmpty"
            // Borrado recursivo de carpeta con archivos en retención legal: no se puede completar.
            or "Folder.HasLegalHold"
            // Notes Fase 7: transiciones/estado inválido de la nota o del adjunto — mismo criterio
            // que TenantEmailAccount.InvalidTransition/EmailAccount.Conflict (409, no 400).
            or "Note.Deleted"
            or "Note.InvalidTransition"
            or "Note.AttachmentDuplicate"
            or "Note.AttachmentLimit"
            // Reminder Fase 6 — conflicto de estado, no de forma: la petición es válida, el
            // recordatorio simplemente ya no está donde el llamador cree.
            or "Reminder.InvalidTransition"
            or "Reminder.DuplicateRequest"
            or "Reminder.SnoozeLimitReached"
            // Task: conflicto de estado, no de forma. BlockedByDependencies y HasOpenSubtasks son
            // retriables — los dos contadores bajan de forma eventual, así que el segundo intento
            // puede pasar; con 400 el llamador dejaría de reintentar.
            or "Task.BlockedByDependencies"
            or "Task.HasOpenSubtasks"
            or "Task.Subtask.Blocked"
            or "Task.Subtask.ParentClosed"
            or "Task.Status.Archived"
            or "Task.Status.NameTaken"
            or "Task.Status.InUse"
            or "Task.Status.CategoryLocked"
            or "Task.Status.LimitReached"
            or "Task.Status.SystemStatus"
            or "Task.InvalidTransition"
            or "Task.CannotAddSubtaskToClosedParent"
            or "Task.MaxDepthExceeded"
            or "Task.TooManyChildren"
            or "Task.WaitingOnClient.TaskClosed"
            or "Task.Dependency.Cycle"
            or "Task.Dependency.Duplicate"
            or "Task.Dependency.AncestorOfSelf"
            or "Task.Dependency.WaitsOnOwnParent"
            or "Task.Dependency.SuccessorClosed"
            or "Task.Trash.NotInTrash"
            or "Task.Reference.FollowsParent"
            or "Task.AlreadyAssigned"
            or "Task.Reference.CustomerLockedWhileWaiting"
            or "Task.Trash.ParentInTrash"
            or "Task.Series.OccurrenceSuperseded"
            or "Task.Label.CodeTaken"
            or "Task.Timer.AlreadyRunning"
            or "Task.Timer.NotRunning"
            or "Task.Time.EntryRunning"
            or "Task.Time.TaskCancelled" => StatusCodes.Status409Conflict,
            "Auth.LockedOut"
            or "Auth.OtpThrottled"
            or "Auth.InvitationAcceptThrottled"
            or "Invitation.ResendLimit"
            or "Onboarding.OtpRateLimited"
            or "Onboarding.ResendCooldown"
            or "Signature.Signer.PinLocked"
            or "Signature.Signer.ChallengeCooldown"
            or "PaymentApp.AdminActionThrottled"
            or "PaymentApp.WebhookThrottled"
            or "PaymentLink.RedemptionThrottled"
            // F3-01 (PW-12): demasiados intentos fallidos de pagar la misma factura.
            or "Payable.TooManyAttempts" => StatusCodes.Status429TooManyRequests,
            "File.TooManyItems"
            or "File.ZipTooLarge"
            or "File.TooManyFolders"
            or "File.TooLarge"
            or "Avatar.TooLarge" => StatusCodes.Status413PayloadTooLarge,
            "File.MultipartCompleteFailed"
            or "File.ExclusiveToClientForms"
            or "File.ClientFormsDestinationNotAllowed"
            or "SendCorrespondenceMessageHandler.AllRecipientsSuppressed"
            or "SendCorrespondenceMessageHandler.SendInProgress"
            // CON-02: el grant venció o se revocó; hay que pasar otra vez por el flujo de conectar.
            or "Connectors.ReconnectRequired" => StatusCodes.Status409Conflict,
            var code
                when (
                    code.StartsWith("Codes.", StringComparison.Ordinal)
                    || code.StartsWith("Referral", StringComparison.Ordinal)
                ) && code.EndsWith("NotFound", StringComparison.Ordinal) => StatusCodes.Status404NotFound,
            "Codes.CodeQuote.Expired"
            or "Codes.CodeDefinition.Expired"
            // F3-03 (SP-07): el enlace del recibo del alta venció.
            or "Onboarding.ReceiptLinkExpired" => StatusCodes.Status410Gone,
            "Persistence.ConcurrencyConflict"
            or "Persistence.UniqueConstraint"
            or "Codes.IdempotencyConflict"
            or "Referrals.IdempotencyConflict"
            or "Referrals.OperationInProgress"
            or "Growth.Idempotency.FingerprintConflict"
            or "Growth.Idempotency.OperationInProgress"
            or "Growth.Idempotency.ReplayUnavailable"
            or "Signature.Request.VersionConflict"
            or "Signature.Request.Scheduled"
            or "Signature.Request.NotSchedulable"
            or "Signature.Request.NotScheduled"
            or "Signature.Sealing.NotFailed"
            or "Signature.Template.NotDraft"
            or "Signature.Signer.Terminal"
            or "Signature.Document.NotAvailable" => StatusCodes.Status409Conflict,
            var code
                when (
                    code.StartsWith("Codes.", StringComparison.Ordinal)
                    || code.StartsWith("Referral", StringComparison.Ordinal)
                )
                    && (
                        code.EndsWith("InvalidTransition", StringComparison.Ordinal)
                        || code.EndsWith("Conflict", StringComparison.Ordinal)
                        || code.EndsWith("LimitReached", StringComparison.Ordinal)
                        || code.EndsWith("NoAvailability", StringComparison.Ordinal)
                    ) => StatusCodes.Status409Conflict,
            var code
                when code
                    is "Codes.CodeDefinition.NotActive"
                        or "Codes.CodeDefinition.NotStarted"
                        or "Codes.CodeDefinition.NotReservable"
                        or "Codes.CodeDefinition.ScopeExcluded"
                        or "Codes.CodeDefinition.ScopeNotIncluded"
                        or "Codes.CodeDefinition.TenantScopeMismatch"
                        or "Codes.CodeRuleVersion.MinimumPurchaseNotMet" => StatusCodes.Status422UnprocessableEntity,
            var code when code.StartsWith("Codes.PaymentOutcomeVerifier.", StringComparison.Ordinal) =>
                StatusCodes.Status503ServiceUnavailable,
            "PaymentMethod.Disabled"
            or "answer.consent_required"
            or "intake.entry_notice_required"
            or "PaymentMethod.UnsupportedForCheckout"
            or "PaymentMethod.UnsupportedByProvider"
            or "PayPal.CheckoutSession.MethodUnsupported"
            // El responsable elegido no podría ejecutar las acciones de la plantilla.
            or "FormRequest.ResponsibleNotAuthorized" => StatusCodes.Status422UnprocessableEntity,
            "PaymentProvider.NotConfigured" => StatusCodes.Status502BadGateway,
            // PEP del Wallet (Campaigns F4): saldo insuficiente para enviar la campaña → 402 Payment
            // Required (el front lo detecta por el code y muestra "faltan $X" + recarga). Si el Wallet no
            // responde, el envío se bloquea (fail-closed) con 503 transitorio.
            "CampaignRun.InsufficientFunds" => StatusCodes.Status402PaymentRequired,
            "CampaignRun.WalletUnavailable" => StatusCodes.Status503ServiceUnavailable,
            "CampaignRun.WalletFrozen" or "sms.walletFrozen" => StatusCodes.Status409Conflict,
            "Subscription.DiscountCode.Unavailable" => StatusCodes.Status503ServiceUnavailable,
            // Cobro de SMS individual (F6): mismo criterio que campañas.
            "sms.insufficientFunds" => StatusCodes.Status402PaymentRequired,
            "sms.walletUnavailable" => StatusCodes.Status503ServiceUnavailable,
            "PayPal.ConfigurationMissing" or "PayPal.WebhookId.Missing" => StatusCodes.Status503ServiceUnavailable,
            "Growth.Idempotency.ConcurrentClaimUnavailable" or "Growth.Idempotency.SavepointsRequired" =>
                StatusCodes.Status503ServiceUnavailable,
            // Administración de credenciales por la oficina (Auth, 03 §15).
            "Auth.CredentialAdmin.ActorNotAllowed"
            or "Auth.CredentialAdmin.OwnerOnly"
            or "Referrals.Code.OwnerOnly"
            or "Auth.CredentialAdmin.SelfNotAllowed"
            or "Auth.CredentialAdmin.TargetProtected"
            or "Auth.CredentialAdmin.Hierarchy"
            or "Auth.PasswordChangeRequired" => StatusCodes.Status403Forbidden,
            "Auth.CredentialAdmin.TargetInactive"
            or "Auth.CredentialAdmin.EmailUnverified"
            or "Auth.CredentialAdmin.InvalidTransition"
            or "Auth.CredentialAdmin.LinkAlreadyUsed"
            or "Auth.CredentialAdmin.EmailChangeCooldown"
            or "User.CredentialResetRequired" => StatusCodes.Status409Conflict,
            "Auth.CredentialAdmin.ReasonRequired" or "Auth.CredentialAdmin.InvalidReason" =>
                StatusCodes.Status400BadRequest,
            "Auth.CredentialAdmin.NoPendingLink" => StatusCodes.Status404NotFound,
            "Auth.CredentialAdmin.TargetRateLimited" => StatusCodes.Status429TooManyRequests,
            "Auth.CredentialAdmin.DeliveryUnavailable" => StatusCodes.Status503ServiceUnavailable,
            "Auth.CredentialAdmin.StaleReauthentication" or "Auth.CredentialAdmin.ActorTokenInvalid" =>
                StatusCodes.Status401Unauthorized,
            // Libro de cuota (BuildingBlocks.Quotas).
            "Quota.OperationMismatch" or "Quota.ReservationNotOpen" => StatusCodes.Status409Conflict,
            "Quota.ReservationNotFound" => StatusCodes.Status404NotFound,
            _ => StatusCodes.Status400BadRequest,
        };
}
